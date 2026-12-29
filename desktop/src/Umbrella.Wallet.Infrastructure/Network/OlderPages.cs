using System.Collections.Concurrent;
using System.Globalization;
using System.Numerics;

namespace Umbrella.Wallet.Infrastructure.Network;

/// <summary>
/// What a history source gave. <paramref name="Complete"/> is false when it did not answer, or answered for
/// only a part of what was asked; the rows are then right, but not all there is. No rows and Complete means
/// nothing happened. No rows and not Complete means nobody said — and the screen must not show the second
/// as the first.
/// </summary>
public sealed record HistoryRead(IReadOnlyList<ChainTx> Rows, bool Complete)
{
    public static HistoryRead NoAnswer { get; } = new([], false);

    public static HistoryRead Of(IReadOnlyList<ChainTx> rows) => new(rows, true);

    /// <summary>Several reads as one: every row, and complete only when each of them was.</summary>
    public static HistoryRead Together(IReadOnlyCollection<HistoryRead> parts) =>
        new(parts.SelectMany(p => p.Rows).ToList(), parts.All(p => p.Complete));
}

/// <summary>One page of a source.</summary>
/// <param name="Next">What to ask the source for the page behind this one; null when there is none.</param>
internal sealed record SourcePage(IReadOnlyList<ChainTx> Rows, string? Next, bool Complete = true);

/// <summary>
/// The pages behind the first one. A source that has more than it gave leaves here how to ask for the next;
/// nothing is asked until the user does.
///
/// Every cursor belongs to an address, so an instance belongs to one open wallet and goes when that wallet is
/// closed (<see cref="WalletHistory"/>). Kept any longer, "load older" in the next wallet — the decoy a
/// duress password opens, for one — would ask about the previous wallet's addresses and keep the answers.
/// </summary>
public sealed class OlderPages
{
    private delegate Task<HistoryRead> NextPage(CancellationToken ct);

    /// <summary>By source and address. A null value is a source read to its beginning.</summary>
    private readonly ConcurrentDictionary<string, NextPage?> _next = new(StringComparer.Ordinal);

    /// <summary>By source and address, the time of the newest row a first page has given.</summary>
    private readonly ConcurrentDictionary<string, long> _newest = new(StringComparer.Ordinal);

    private readonly ConcurrentDictionary<string, MovementLedger> _ledgers = new(StringComparer.Ordinal);

    /// <summary>True when some source has a page that was not read.</summary>
    public bool Any => _next.Values.Any(next => next is not null);

    /// <summary>One more page from every source that has one. A source that does not answer keeps its place.</summary>
    public async Task<HistoryRead> ReadAsync(CancellationToken ct = default) =>
        HistoryRead.Together(await Task.WhenAll(_next.Values.OfType<NextPage>().Select(next => next(ct))));

    /// <summary>
    /// Reads one page and remembers the next. <paramref name="read"/> is given the cursor (null for the first
    /// page) and returns null, or throws, when there was no answer.
    /// </summary>
    /// <param name="severalRows">
    /// The source lists transfers, not transactions, so one transaction can be several rows and a page can end
    /// in the middle of it. The rows of one transaction are added up, and the last transaction of a page that
    /// has another behind it waits for that page. Only for a cursor that continues exactly where the page
    /// ended: one that overlaps would count a transfer twice.
    /// </param>
    internal Task<HistoryRead> PageAsync(
        string source, Func<string?, CancellationToken, Task<SourcePage?>> read, CancellationToken ct, bool severalRows = false) =>
        PageAsync(source, null, [], read, severalRows, ct);

    private async Task<HistoryRead> PageAsync(
        string source, string? cursor, IReadOnlyList<ChainTx> held,
        Func<string?, CancellationToken, Task<SourcePage?>> read, bool severalRows, CancellationToken ct)
    {
        if (await AnswerAsync(c => read(cursor, c), ct) is not { } page) return HistoryRead.NoAnswer;

        var rows = page.Rows;
        // A cursor that leads back to the same page is a server without paging, not an endless history.
        var next = page.Next == cursor ? null : page.Next;
        if (severalRows)
        {
            rows = [.. held, .. page.Rows];
            held = next is null || rows.Count == 0 ? [] : rows.Where(r => r.Hash == rows[^1].Hash).ToList();
            rows = OnePerTransaction(rows.Except(held, ReferenceEqualityComparer.Instance).Cast<ChainTx>());
        }

        NextPage? then = next is null ? null : c => PageAsync(source, next, held, read, severalRows, c);
        if (cursor is not null) _next[source] = then;
        else FirstPage(source, rows, then);
        return new HistoryRead(rows, page.Complete);
    }

    /// <summary>
    /// The first page is read again at every refresh, and must not take the user back to page two — with one
    /// exception. When all of it is newer than anything seen before, more arrived than fits a page: what lies
    /// between was never read, and continuing from the old place would step over it. The walk starts again from
    /// here, and what is met twice is listed once.
    /// </summary>
    private void FirstPage(string source, IReadOnlyList<ChainTx> rows, NextPage? then)
    {
        var timed = rows.Where(r => r.UnixMs > 0).Select(r => r.UnixMs).ToList();
        var gap = timed.Count > 0 && _newest.TryGetValue(source, out var seen) && timed.Min() > seen;
        if (timed.Count > 0) _newest.AddOrUpdate(source, timed.Max(), (_, old) => Math.Max(old, timed.Max()));

        // A page with nothing behind it says nothing about the next refresh, so it is not written down.
        if (then is null) return;
        if (gap) _next[source] = then;
        else _next.TryAdd(source, then);
    }

    /// <summary>For a source whose first page was read somewhere else: where "older" starts, unless it already has.</summary>
    internal void RememberFirst(string source, Func<CancellationToken, Task<HistoryRead>> next) =>
        _next.TryAdd(source, new NextPage(next));

    /// <summary>Forgets where the sources whose names start with <paramref name="prefix"/> stopped.</summary>
    internal void Forget(string prefix, string? except = null)
    {
        foreach (var source in _next.Keys.Concat(_newest.Keys).Concat(_ledgers.Keys)
                     .Where(k => k != except && k.StartsWith(prefix, StringComparison.Ordinal)).Distinct().ToList())
        {
            _next.TryRemove(source, out _);
            _newest.TryRemove(source, out _);
            _ledgers.TryRemove(source, out _);
        }
    }

    /// <summary>
    /// The same for a source that lists signed changes, numbered pages of them: they are added up in this
    /// source's own <see cref="MovementLedger"/>, so neither a page that ends inside a transaction nor one that
    /// moved because something new arrived can make an amount wrong.
    /// </summary>
    /// <param name="row">The row for a transaction, or null when it is not one to list.</param>
    internal async Task<HistoryRead> MovementsAsync(
        string source, Func<int, CancellationToken, Task<MovementPage?>> read, Func<NetMovement, ChainTx?> row,
        CancellationToken ct, bool deeper = false)
    {
        var ledger = LedgerFor(source);
        var number = deeper ? ledger.PagesOf(source, "") : 0;
        if (await AnswerAsync(c => read(number, c), ct) is not { } page) return HistoryRead.NoAnswer;

        ledger.Add(source, "", page, first: !deeper);
        Remember(source, ledger.HasOlder([source]) ? c => MovementsAsync(source, read, row, c, deeper: true) : null);
        return HistoryRead.Of(ledger.Settled([source]).Select(row).OfType<ChainTx>().ToList());
    }

    internal MovementLedger LedgerFor(string source) => _ledgers.GetOrAdd(source, _ => new MovementLedger());

    /// <summary>For a source that knows by itself where it stopped.</summary>
    internal void Remember(string source, Func<CancellationToken, Task<HistoryRead>>? next) =>
        _next[source] = next is null ? null : new NextPage(next);

    /// <summary>Whatever goes wrong with one server is no answer from it. The caller's own cancel is not.</summary>
    internal static async Task<T?> AnswerAsync<T>(Func<CancellationToken, Task<T?>> ask, CancellationToken ct) where T : class
    {
        try
        {
            return await ask(ct);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            return null;
        }
    }

    /// <summary>
    /// The first of <paramref name="servers"/> that answers, each with the explorers' own time limit. A
    /// server's failure hands over to the next one; the list is the caller's, so a server the user chose
    /// stays the only one asked.
    /// </summary>
    internal static async Task<T?> FirstAnswerAsync<T>(
        IEnumerable<string> servers, Func<string, CancellationToken, Task<T?>> ask, CancellationToken ct) where T : class
    {
        foreach (var server in servers)
        {
            using var attempt = CancellationTokenSource.CreateLinkedTokenSource(ct);
            attempt.CancelAfter(ExplorerHttp.AttemptDeadline);
            try
            {
                if (await ask(server.TrimEnd('/'), attempt.Token) is { } answer) return answer;
            }
            catch (Exception) when (!ct.IsCancellationRequested)
            {
                // this server failed; the next one is asked
            }
        }

        return null;
    }

    /// <summary>
    /// One row per transaction, asset and direction. A transaction that paid the wallet twice was listed with
    /// the first of the two amounts alone, because the list keeps one row per transaction.
    /// </summary>
    internal static List<ChainTx> OnePerTransaction(IEnumerable<ChainTx> rows)
    {
        var list = new List<ChainTx>();
        var at = new Dictionary<(string, string, string), int>();
        foreach (var row in rows)
        {
            if (row.Hash.Length > 0 && at.TryGetValue((row.Hash, row.Asset, row.Kind), out var i))
            {
                list[i] = list[i] with { Amount = Add(list[i].Amount, row.Amount) };
                continue;
            }

            at.TryAdd((row.Hash, row.Asset, row.Kind), list.Count);
            list.Add(row);
        }

        return list;
    }

    /// <summary>Two amounts as written ("1.5", "0.000000000000000001") added without rounding: a decimal holds 28 digits, a token's amount can have more.</summary>
    private static string Add(string a, string b)
    {
        static (BigInteger Units, int Scale) Read(string s)
        {
            var dot = s.IndexOf('.');
            return (BigInteger.Parse(s.Replace(".", "", StringComparison.Ordinal), CultureInfo.InvariantCulture), dot < 0 ? 0 : s.Length - dot - 1);
        }

        var (x, xs) = Read(a);
        var (y, ys) = Read(b);
        var scale = Math.Max(xs, ys);
        var sum = x * BigInteger.Pow(10, scale - xs) + y * BigInteger.Pow(10, scale - ys);
        return OnChainHistoryClient.ScaleDown(sum.ToString(CultureInfo.InvariantCulture), scale);
    }
}

/// <summary>
/// One open wallet's history: the readers, and where each of their sources stopped.
///
/// The three go together so they can only be replaced together. Two of them used to live as long as the
/// program, which was harmless while they remembered nothing; with cursors in them the next wallet would have
/// carried on with this one's addresses. Closing it also stops what it was still asking: a list of addresses
/// read one after another must not go on being read while another wallet is on the screen.
/// </summary>
public sealed class WalletHistory
{
    private readonly OlderPages _older = new();
    private readonly CancellationTokenSource _closed = new();

    /// <param name="http">What the requests go through; null for the wallet's own route (Tor, proxy, kill-switch).</param>
    public WalletHistory(HttpClient? http = null)
    {
        Chains = new OnChainHistoryClient(http, _older);
        Accounts = new AccountHistoryClient(http, _older);
        Coins = new CoinHistoryClient(http, _older);
    }

    public OnChainHistoryClient Chains { get; }
    public AccountHistoryClient Accounts { get; }
    public CoinHistoryClient Coins { get; }

    /// <summary>Cancelled when the wallet is closed.</summary>
    public CancellationToken Closed => _closed.Token;

    /// <summary>True when some source has more than it was asked for.</summary>
    public bool HasOlder => !_closed.IsCancellationRequested && _older.Any;

    /// <summary>One more page from every source that has one.</summary>
    public Task<HistoryRead> ReadOlderAsync() => _older.ReadAsync(Closed);

    /// <summary>Drops the pages asked with the user's explorer key: a key taken back is not used again.</summary>
    public void ForgetKeyedPages() => _older.Forget(OnChainHistoryClient.Keyed);

    public void Close() => _closed.Cancel();
}
