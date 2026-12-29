using System.Numerics;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>One signed change to an address's balance, as an explorer lists it.</summary>
/// <param name="Asset">Which asset changed, in the source's own words.</param>
/// <param name="Id">Tells it from every other change its source lists; the same change read twice has the same one.</param>
/// <param name="Block">Its block, or <see cref="MovementLedger.Unconfirmed"/>.</param>
internal sealed record Movement(string Hash, string Asset, string Id, BigInteger Value, long Block, long UnixMs, string Counterparty = "");

/// <summary>One page of changes, newest first.</summary>
/// <param name="Oldest">The lowest block on the page, whatever was left out of <paramref name="Movements"/>.</param>
/// <param name="More">The source has more behind this page.</param>
internal sealed record MovementPage(IReadOnlyList<Movement> Movements, long Oldest, bool More);

/// <summary>What one transaction did to the wallet in one asset.</summary>
internal sealed record NetMovement(string Hash, string Asset, BigInteger Moved, long UnixMs, string Counterparty);

/// <summary>
/// Adds up what explorers list as separate changes — several to a transaction, spread over the wallet's
/// addresses and over pages — into one figure per transaction.
///
/// A figure is given only once nothing unread can still change it. A payment of 5 with 95 in change is −100 at
/// one address and +95 at another: with the second address unread, or its page cut above that block, the
/// transaction would be listed as a send of 100. So a page that has more behind it vouches only for the blocks
/// above its oldest one, and a transaction is given only from blocks every address has been read to.
/// </summary>
internal sealed class MovementLedger
{
    /// <summary>The block of a change that is in none yet: newer than every one that is.</summary>
    public const long Unconfirmed = long.MaxValue - 1;

    private const long NothingRead = long.MaxValue;
    private const long ToTheBeginning = -1;

    /// <summary>
    /// A block's time and this computer's can disagree, and an explorer lags: a transaction this close to
    /// when an address was read may not have been listed there yet.
    /// </summary>
    private static readonly long LagMs = (long)TimeSpan.FromHours(1).TotalMilliseconds;

    private sealed class Reading
    {
        public readonly Dictionary<string, Movement> Items = new(StringComparer.Ordinal);
        /// <summary>Everything ABOVE this block is known.</summary>
        public long DownTo = NothingRead;
        public long Newest = ToTheBeginning;
        public long AtMs;
        public int Pages;
    }

    private readonly Dictionary<(string Address, string Source), Reading> _readings = [];
    private readonly object _gate = new();

    /// <summary>Adds a page of <paramref name="address"/>. Reading the same one again changes nothing.</summary>
    /// <param name="source">Whose page it is. Two explorers number the same change differently, so theirs are never added together.</param>
    /// <param name="first">The newest page, which every refresh reads again.</param>
    public void Add(string address, string source, MovementPage page, bool first)
    {
        lock (_gate)
        {
            if (!_readings.TryGetValue((address, source), out var reading)) _readings[(address, source)] = reading = new Reading();

            // More arrived since the last read than fits a page: what lies between is not known, so what was
            // read below it no longer counts as read.
            if (first && page.More && reading.Pages > 0 && page.Oldest > reading.Newest)
                _readings[(address, source)] = reading = new Reading();

            // A transaction is in one block: seen again in another one (mined at last, or a reorganisation),
            // what was noted under the old one goes.
            foreach (var moved in page.Movements.GroupBy(m => m.Hash, StringComparer.OrdinalIgnoreCase))
            {
                var block = moved.First().Block;
                foreach (var stale in reading.Items.Where(i => i.Value.Block != block &&
                             i.Value.Hash.Equals(moved.Key, StringComparison.OrdinalIgnoreCase)).Select(i => i.Key).ToList())
                    reading.Items.Remove(stale);
            }

            foreach (var m in page.Movements)
            {
                reading.Items[m.Id] = m;
                if (m.Block != Unconfirmed) reading.Newest = Math.Max(reading.Newest, m.Block);
            }

            if (page.Oldest != Unconfirmed) reading.Newest = Math.Max(reading.Newest, page.Oldest);
            reading.DownTo = page.More ? Math.Min(reading.DownTo, page.Oldest) : ToTheBeginning;
            if (first) reading.AtMs = DateTimeOffset.UtcNow.ToUnixTimeMilliseconds();
            reading.Pages = first ? Math.Max(reading.Pages, 1) : reading.Pages + 1;
        }
    }

    /// <summary>How many pages of an address a source has given.</summary>
    public int PagesOf(string address, string source)
    {
        lock (_gate) return _readings.TryGetValue((address, source), out var reading) ? reading.Pages : 0;
    }

    /// <summary>The block a source's next page of an address starts at.</summary>
    public long DownTo(string address, string source)
    {
        lock (_gate) return _readings.TryGetValue((address, source), out var reading) ? reading.DownTo : NothingRead;
    }

    /// <summary>True once some source has answered about an address.</summary>
    public bool HasRead(string address)
    {
        lock (_gate) return _readings.Keys.Any(k => k.Address == address);
    }

    public bool HasOlder(IReadOnlyCollection<string> addresses) => HeldBackBy(addresses).Count > 0;

    /// <summary>
    /// The addresses whose unread pages hold the most back, and the source that has read each one furthest.
    /// Reading on in only these brings the next stretch of the list for the fewest questions.
    /// </summary>
    public IReadOnlyList<(string Address, string Source)> HeldBackBy(IReadOnlyCollection<string> addresses)
    {
        lock (_gate)
        {
            var floor = Floor(addresses);
            if (floor is NothingRead or ToTheBeginning) return [];
            return addresses.Distinct()
                .Select(a => (Address: a, Deepest: ReadingsOf(a).OrderBy(r => r.Reading.DownTo).First()))
                .Where(x => x.Deepest.Reading.DownTo == floor)
                .Select(x => (x.Address, x.Deepest.Source))
                .ToList();
        }
    }

    /// <summary>What is certain, newest first: per transaction and asset, what moved in or out of all the addresses together.</summary>
    /// <param name="allReadNow">
    /// False when some of the addresses were not read this time. What happened since the longest-ago read is
    /// then left out: one side of it may be missing.
    /// </param>
    public IReadOnlyList<NetMovement> Settled(IReadOnlyCollection<string> addresses, bool allReadNow = true)
    {
        lock (_gate)
        {
            var own = addresses.Distinct().ToList();
            var floor = Floor(own);
            if (floor == NothingRead) return [];
            var until = allReadNow ? long.MaxValue : own.Min(a => ReadingsOf(a).Max(r => r.Reading.AtMs)) - LagMs;

            // From the deepest reading of each address; a transaction it does not have comes from another.
            var certain = new List<Movement>();
            foreach (var address in own)
            {
                var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach (var (_, reading) in ReadingsOf(address).OrderBy(r => r.Reading.DownTo).ToList())
                {
                    var known = reading.Items.Values.Where(m => m.Block > reading.DownTo && !taken.Contains(m.Hash)).ToList();
                    certain.AddRange(known);
                    taken.UnionWith(known.Select(m => m.Hash));
                }
            }

            return Net(certain.Where(m => m.Block > floor && m.UnixMs <= until));
        }
    }

    /// <summary>Changes that are all there is about their transactions, added up; nothing moved is no transaction.</summary>
    public static List<NetMovement> Net(IEnumerable<Movement> movements) =>
        movements
            .GroupBy(m => (Hash: m.Hash.ToLowerInvariant(), m.Asset))
            .Select(g => (Block: g.Max(m => m.Block), Moved: g.Aggregate(BigInteger.Zero, (sum, m) => sum + m.Value), All: g))
            .Where(t => !t.Moved.IsZero)
            .OrderByDescending(t => t.Block)
            .Select(t => new NetMovement(t.All.First().Hash, t.All.Key.Asset, t.Moved, t.All.Max(m => m.UnixMs),
                t.All.Where(m => m.Value.Sign == t.Moved.Sign).Select(m => m.Counterparty).FirstOrDefault(c => c.Length > 0) ?? ""))
            .ToList();

    /// <summary>The block below which at least one address is not fully known.</summary>
    private long Floor(IEnumerable<string> addresses) =>
        addresses.Select(a => ReadingsOf(a).Select(r => r.Reading.DownTo).DefaultIfEmpty(NothingRead).Min())
            .DefaultIfEmpty(ToTheBeginning).Max();

    private IEnumerable<(string Source, Reading Reading)> ReadingsOf(string address) =>
        _readings.Where(r => r.Key.Address == address).Select(r => (r.Key.Source, r.Value));
}
