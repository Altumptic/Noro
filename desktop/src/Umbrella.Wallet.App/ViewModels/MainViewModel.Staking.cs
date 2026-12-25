using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Umbrella.Wallet.Core.Amounts;
using Umbrella.Wallet.Core.Chains;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Core.Polkadot;
using Umbrella.Wallet.Core.Seed;
using Umbrella.Wallet.Core.Ton;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.App.ViewModels;

/// <summary>A coin that can be staked from this wallet, with where its staking stands.</summary>
public sealed partial class StakeChainViewModel : ObservableObject
{
    public StakeChainViewModel(string symbol, string name)
    {
        Symbol = symbol;
        Name = name;
    }

    public string Symbol { get; }
    public string Name { get; }

    [ObservableProperty] private string _available = "—";
    [ObservableProperty] private string _staked = "—";
    [ObservableProperty] private string _rewards = "—";
    [ObservableProperty] private string _pending = string.Empty;
    [ObservableProperty] private string _apr = "—";   // until the network's own figures are read
    [ObservableProperty] private string _note = string.Empty;
    [ObservableProperty] private bool _loading = true;
    [ObservableProperty] private bool _canClaim;
    [ObservableProperty] private bool _canUnstake;
    [ObservableProperty] private bool _canWithdraw;

    public string StakeParameter => $"{Symbol}|stake";
    public string ClaimParameter => $"{Symbol}|claim";
    public string UnstakeParameter => $"{Symbol}|unstake";
    public string WithdrawParameter => $"{Symbol}|withdraw";

    /// <summary>TRON, Cardano and Polkadot unstake the account as a whole; the others do it per position.</summary>
    public bool ChainUnstake => CanUnstake && Symbol is "TRX" or "ADA" or "DOT";
    public bool ChainWithdraw => CanWithdraw && Symbol is "TRX" or "DOT";

    partial void OnCanUnstakeChanged(bool value) => OnPropertyChanged(nameof(ChainUnstake));
    partial void OnCanWithdrawChanged(bool value) => OnPropertyChanged(nameof(ChainWithdraw));

    public bool HasPending => !string.IsNullOrEmpty(Pending);
    public bool HasNote => !string.IsNullOrEmpty(Note);
    public bool HasItems => Items.Count > 0;

    partial void OnPendingChanged(string value) => OnPropertyChanged(nameof(HasPending));
    partial void OnNoteChanged(string value) => OnPropertyChanged(nameof(HasNote));

    /// <summary>The separate positions: a Solana stake account each, a Cosmos delegation each.</summary>
    public ObservableCollection<StakeItemViewModel> Items { get; } = [];

    public void SetItems(IEnumerable<StakeItemViewModel> items)
    {
        Items.Clear();
        foreach (var i in items) Items.Add(i);
        OnPropertyChanged(nameof(HasItems));
    }

    public string BadgeColor => CoinBadge.Color(Symbol);
    public string BadgeGlyph => CoinGlyphs.For(Symbol);
    public Avalonia.Media.Imaging.Bitmap? BadgeLogo => CoinBadge.Logo(Symbol);
    public bool HasBadgeLogo => CoinBadge.HasLogo(Symbol);
    public string BadgeBg => HasBadgeLogo ? "Transparent" : BadgeColor;
}

/// <summary>One position inside a coin's staking: what it is, how much, and what can be done with it now.</summary>
public sealed record StakeItemViewModel(
    string Symbol, string Id, string Title, string Detail, string Amount, bool CanUnstake, bool CanWithdraw)
{
    public string UnstakeParameter => $"{Symbol}|unstake|{Id}";
    public string WithdrawParameter => $"{Symbol}|withdraw|{Id}";
}

/// <summary>A validator or Super Representative in the stake form's picker.</summary>
public sealed record StakeValidatorOption(string Id, string Title, string Detail);

/// <summary>
/// Staking from this wallet — real transactions, signed here, on the networks where the wallet
/// already signs safely: TRON (Stake 2.0: freeze, vote, claim, unfreeze), Solana (native stake accounts
/// at seeds of the wallet's own key), the Cosmos Hub (delegate, claim, undelegate), NEAR (a validator's pool), Cardano (delegation to a stake pool), Polkadot (a nomination pool) and TON (a nominator pool). Every action is
/// built, reviewed, confirmed with the password like a send, and shown in Activity. The other networks
/// stay listed with how staking works there.
/// </summary>
public partial class MainViewModel
{
    private readonly TronStakingClient _tronStaking = new();
    private readonly SolanaStakingClient _solStaking = new();
    private readonly CosmosStakingClient _atomStaking = new();

    private readonly NearStakingClient _nearStaking = new();
    private readonly CardanoStakingClient _adaStaking = new();
    private readonly PolkadotStakingClient _dotStaking = new();
    private readonly TonStakingClient _tonStaking = new();

    private TronStakePosition? _tronStake;
    private SolStakePosition? _solStake;
    private AtomStakePosition? _atomStake;
    private NearStakePosition? _nearStake;
    private DotStakePosition? _dotStake;
    private TonStakePosition? _tonStake;
    private readonly Dictionary<string, IReadOnlyList<StakeValidatorOption>> _validatorCache = new(StringComparer.Ordinal);

    /// <summary>The coins this wallet stakes itself.</summary>
    public ObservableCollection<StakeChainViewModel> StakeChains { get; } = [];

    public bool HasStakeChains => StakeChains.Count > 0;

    // --- the action panel ---------------------------------------------------------------------------

    [ObservableProperty] private bool _stakeActionOpen;
    [ObservableProperty] private string _stakeActionTitle = string.Empty;
    [ObservableProperty] private string _stakeActionHint = string.Empty;
    [ObservableProperty] private bool _stakeNeedsAmount;
    [ObservableProperty] private bool _stakeNeedsValidator;
    [ObservableProperty] private string _stakeAmount = string.Empty;
    [ObservableProperty] private StakeValidatorOption? _selectedStakeValidator;
    [ObservableProperty] private string _stakeReview = string.Empty;
    [ObservableProperty] private string _stakeError = string.Empty;

    /// <summary>A staking action's error as the user reads it — the network clients write English
    /// (<see cref="SendErrorText"/>).</summary>
    public string StakeErrorShown => SendErrorText.Localize(StakeError);
    [ObservableProperty] private string _stakeResult = string.Empty;
    [ObservableProperty] private string _stakePassword = string.Empty;
    [ObservableProperty] private bool _isStakeWorking;

    public ObservableCollection<StakeValidatorOption> StakeValidators { get; } = [];

    public bool HasStakeReview => !string.IsNullOrEmpty(StakeReview);
    public bool HasStakeError => !string.IsNullOrEmpty(StakeError);
    public bool HasStakeResult => !string.IsNullOrEmpty(StakeResult);

    partial void OnStakeReviewChanged(string value) => OnPropertyChanged(nameof(HasStakeReview));
    partial void OnStakeErrorChanged(string value)
    {
        OnPropertyChanged(nameof(HasStakeError));
        OnPropertyChanged(nameof(StakeErrorShown));
    }
    partial void OnStakeResultChanged(string value) => OnPropertyChanged(nameof(HasStakeResult));
    partial void OnStakeAmountChanged(string value) => StakeReview = string.Empty;
    partial void OnSelectedStakeValidatorChanged(StakeValidatorOption? value) => StakeReview = string.Empty;

    private string _stakeSymbol = string.Empty;
    private string _stakeKind = string.Empty;
    private string _stakeTarget = string.Empty;
    private StakeQuote? _stakeQuote;

    private static readonly string[] StakeableHere = ["TRX", "SOL", "ATOM", "NEAR", "ADA", "DOT", "TON"];

    private WalletAccountViewModel? OwnAccount(string symbol) =>
        Accounts.FirstOrDefault(a => a.Symbol == symbol && a.SupportStatus is "Ready" or "Receive only"
                                     && IsRealAddress(a.Address) && a.Derivation != "external");

    /// <summary>Reads every position again. Called when Staking opens and after every action.</summary>
    [RelayCommand]
    private async Task RefreshStakingAsync()
    {
        if (!IsUnlocked) return;
        SyncStakeChains();
        var tasks = new List<Task>();
        foreach (var chain in StakeChains.ToList())
        {
            var account = OwnAccount(chain.Symbol);
            if (account is null) continue;
            chain.Loading = true;
            tasks.Add(chain.Symbol switch
            {
                "TRX" => LoadTronStakeAsync(chain, account),
                "SOL" => LoadSolStakeAsync(chain, account),
                "NEAR" => LoadNearStakeAsync(chain, account),
                "ADA" => LoadAdaStakeAsync(chain, account),
                "DOT" => LoadDotStakeAsync(chain, account),
                "TON" => LoadTonStakeAsync(chain, account),
                _ => LoadAtomStakeAsync(chain, account),
            });
        }
        await Task.WhenAll(tasks);
    }

    /// <summary>One card per coin this wallet can stake itself, in a fixed order.</summary>
    private void SyncStakeChains()
    {
        foreach (var symbol in StakeableHere)
        {
            var account = OwnAccount(symbol);
            var existing = StakeChains.FirstOrDefault(c => c.Symbol == symbol);
            if (account is null)
            {
                if (existing is not null) StakeChains.Remove(existing);
                continue;
            }
            if (existing is null)
            {
                var name = ChainCatalog.All.FirstOrDefault(c => c.Symbol == symbol)?.Name ?? symbol;
                StakeChains.Insert(Math.Min(StakeChains.Count, Array.IndexOf(StakeableHere, symbol)), new StakeChainViewModel(symbol, name));
            }
        }
        OnPropertyChanged(nameof(HasStakeChains));
        foreach (var chain in StakeChains)
            if (OwnAccount(chain.Symbol) is { } a)
                chain.Available = Coin(Unstaked(a), chain.Symbol);
    }

    /// <summary>The part of a balance not in a stake. Polkadot counts a pool stake inside the account's own balance; elsewhere it is outside it.</summary>
    private decimal Unstaked(WalletAccountViewModel account) =>
        account.Symbol == "DOT" && _dotStake is { } s
            ? Math.Max(0, (decimal)account.Amount - PolkadotSendRules.ToDot(s.Staked + s.Unbonding + s.Withdrawable))
            : (decimal)account.Amount;

    private string Coin(decimal amount, string symbol) => $"{amount.ToString("0.######", Fx.Culture)} {symbol}";

    private string WithValue(decimal amount, string symbol)
    {
        var price = Accounts.FirstOrDefault(a => a.Symbol == symbol && a.Price > 0)?.Price ?? 0;
        return price > 0 && !IsBalanceHidden ? $"{Coin(amount, symbol)} · {Fx.Money((double)amount * price)}" : Coin(amount, symbol);
    }

    private async Task LoadTronStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _tronStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _tronStake = position;
        chain.Note = string.Empty;
        var frozen = position.FrozenSun / (decimal)TronStaking.SunPerTrx;
        chain.Staked = WithValue(frozen, "TRX");
        chain.Rewards = WithValue(position.RewardSun / (decimal)TronStaking.SunPerTrx, "TRX");
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = position.RewardSun > 0;
        chain.CanUnstake = position.FrozenSun > 0;
        chain.CanWithdraw = position.WithdrawableSun > 0;
        chain.Pending = position.UnfreezingSun > 0
            ? string.Format(Loc.Instance["stake.tronUnfreezing"], Coin(position.UnfreezingSun / (decimal)TronStaking.SunPerTrx, "TRX"),
                position.NextUnfreeze?.ToLocalTime().ToString("d MMM", Fx.Culture) ?? "—")
            : position.WithdrawableSun > 0
                ? string.Format(Loc.Instance["stake.ready"], Coin(position.WithdrawableSun / (decimal)TronStaking.SunPerTrx, "TRX"))
                : string.Empty;
        var votedFor = position.VotedFor is null ? null : (await StakeValidatorsAsync("TRX")).FirstOrDefault(v => v.Id == position.VotedFor)?.Title ?? Shorten(position.VotedFor);
        chain.SetItems(position.VotesCast > 0 && votedFor is not null
            ? [new StakeItemViewModel("TRX", position.VotedFor!, votedFor, string.Format(Loc.Instance["stake.tronVotes"], position.VotesCast.ToString("N0", Fx.Culture)),
                Coin(frozen, "TRX"), false, false)]
            : []);
    }

    private async Task LoadSolStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _solStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _solStake = position;
        chain.Note = string.Empty;
        chain.Staked = WithValue(SolanaRpc.ToSol(position.Staked), "SOL");
        chain.Rewards = Loc.Instance["stake.solCompounds"];
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = false;
        chain.CanUnstake = position.Accounts.Any(a => a.CanDeactivate);
        chain.CanWithdraw = position.Accounts.Any(a => a.CanWithdraw);
        chain.Pending = position.CoolingDown > 0
            ? string.Format(Loc.Instance["stake.solCooling"], Coin(SolanaRpc.ToSol(position.CoolingDown), "SOL"))
            : string.Empty;
        var validators = await StakeValidatorsAsync("SOL");
        chain.SetItems(position.Accounts.Select(a => new StakeItemViewModel("SOL", a.Address,
            a.Voter is null ? Shorten(a.Address) : validators.FirstOrDefault(v => v.Id == a.Voter)?.Title ?? Shorten(a.Voter),
            Loc.Instance["stake.solState." + a.State], Coin(SolanaRpc.ToSol(a.Lamports), "SOL"), a.CanDeactivate, a.CanWithdraw)));
    }

    private async Task LoadAtomStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _atomStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _atomStake = position;
        chain.Note = string.Empty;
        chain.Staked = WithValue(position.Staked, "ATOM");
        chain.Rewards = WithValue(decimal.Round(position.Rewards, 6), "ATOM");
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = position.Rewards >= 0.000001m;
        chain.CanUnstake = position.Delegations.Count > 0;
        chain.CanWithdraw = false;   // undelegated ATOM comes back by itself after 21 days
        chain.Pending = position.Unbonding.Count > 0
            ? string.Format(Loc.Instance["stake.atomUnbonding"], Coin(position.Unbonding.Sum(u => u.Atom), "ATOM"),
                position.Unbonding.Min(u => u.CompletesAt).ToLocalTime().ToString("d MMM", Fx.Culture))
            : string.Empty;
        var validators = await StakeValidatorsAsync("ATOM");
        chain.SetItems(position.Delegations.Select(d => new StakeItemViewModel("ATOM", d.Validator,
            validators.FirstOrDefault(v => v.Id == d.Validator)?.Title ?? Shorten(d.Validator),
            string.Format(Loc.Instance["stake.atomReward"], Coin(decimal.Round(d.RewardAtom, 6), "ATOM")),
            Coin(d.StakedAtom, "ATOM"), true, false)));
    }

    private async Task LoadNearStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _nearStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _nearStake = position;
        chain.Note = string.Empty;
        chain.Staked = WithValue(NearTransactions.ToNear(position.Staked), "NEAR");
        chain.Rewards = Loc.Instance["stake.solCompounds"];   // the pool adds them each epoch, as Solana does
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = false;
        chain.CanUnstake = position.Staked > 0;
        chain.CanWithdraw = position.Withdrawable > 0;
        chain.Pending = string.Join(" · ", new[]
        {
            position.Unstaking > 0 ? string.Format(Loc.Instance["stake.nearUnstaking"], Coin(NearTransactions.ToNear(position.Unstaking), "NEAR")) : null,
            position.Withdrawable > 0 ? string.Format(Loc.Instance["stake.ready"], Coin(NearTransactions.ToNear(position.Withdrawable), "NEAR")) : null,
        }.Where(p => p is not null));
        chain.SetItems(position.Pools.Select(p => new StakeItemViewModel("NEAR", p.Pool, p.Pool,
            p.Unstaked <= 0 ? string.Empty
                : string.Format(Loc.Instance[p.Withdrawable ? "stake.ready" : "stake.nearUnstaking"], Coin(NearTransactions.ToNear(p.Unstaked), "NEAR")),
            Coin(NearTransactions.ToNear(p.Staked), "NEAR"), p.Staked > 0, p.Withdrawable)));
    }

    private async Task LoadAdaStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _adaStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        chain.Note = string.Empty;
        // Delegated ADA is not moved: the same coins are both "available" and "staked".
        chain.Staked = WithValue(position.Pool is null ? 0 : position.Balance / 1_000_000m, "ADA");
        chain.Rewards = WithValue(position.Rewards / 1_000_000m, "ADA");
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = position.Rewards > 0;
        chain.CanUnstake = position.Registered;
        chain.CanWithdraw = false;   // everything comes back in the transaction that ends the delegation
        chain.Pending = string.Empty;
        if (position.Pool is not { } pool)
        {
            chain.SetItems([]);
            return;
        }

        var title = (await StakeValidatorsAsync("ADA")).FirstOrDefault(v => v.Id == pool)?.Title ?? Shorten(pool);
        chain.SetItems([new StakeItemViewModel("ADA", pool, title,
            string.Format(Loc.Instance["stake.adaDeposit"], Coin(position.Deposit / 1_000_000m, "ADA")),
            Coin(position.Balance / 1_000_000m, "ADA"), false, false)]);
    }

    private async Task LoadDotStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _dotStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _dotStake = position;
        chain.Note = string.Empty;
        chain.Available = Coin(Unstaked(account), "DOT");
        chain.Staked = WithValue(PolkadotSendRules.ToDot(position.Staked), "DOT");
        chain.Rewards = WithValue(decimal.Round(PolkadotSendRules.ToDot(position.Rewards), 6), "DOT");
        _ = ShowStakeYieldAsync(chain);   // its own read: the position does not wait for it
        chain.CanClaim = position.Rewards > 0;
        chain.CanUnstake = position.Staked > 0;
        chain.CanWithdraw = position.Withdrawable > 0;
        chain.Pending = string.Join(" · ", new[]
        {
            position.Unbonding > 0 ? string.Format(Loc.Instance["stake.dotUnbonding"], Coin(PolkadotSendRules.ToDot(position.Unbonding), "DOT"), position.ErasToNext) : null,
            position.Withdrawable > 0 ? string.Format(Loc.Instance["stake.ready"], Coin(PolkadotSendRules.ToDot(position.Withdrawable), "DOT")) : null,
        }.Where(p => p is not null));
        chain.SetItems(position.PoolId is { } id
            ? [new StakeItemViewModel("DOT", id.ToString(CultureInfo.InvariantCulture), DotPoolTitle(id, position.PoolName), string.Empty,
                Coin(PolkadotSendRules.ToDot(position.Staked), "DOT"), false, false)]
            : []);
    }

    private static string DotPoolTitle(uint id, string? name) => name is null ? $"#{id}" : $"#{id} {name}";

    /// <summary>The stake as the form shows it, rounded down so it is never more than is staked.</summary>
    private static decimal ShownDotStake(DotStakePosition position) => Math.Floor(PolkadotSendRules.ToDot(position.Staked) * 1_000_000m) / 1_000_000m;

    private async Task LoadTonStakeAsync(StakeChainViewModel chain, WalletAccountViewModel account)
    {
        var position = await _tonStaking.PositionAsync(account.Address);
        chain.Loading = false;
        if (position is null)
        {
            chain.Note = Loc.Instance["stake.unread"];
            return;
        }

        _tonStake = position;
        chain.Note = string.Empty;
        chain.Staked = WithValue(TonStakingClient.ToTon(position.Staked), "TON");
        chain.Rewards = Loc.Instance["stake.tonCompounds"];
        chain.Apr = "—";   // the pools publish no figure on chain, and none is typed in its place
        chain.CanClaim = false;
        chain.CanUnstake = position.Staked > 0;
        chain.CanWithdraw = position.Pools.Any(p => p.Member.CanCollect);
        chain.Pending = string.Empty;   // each pool says its own below
        chain.SetItems(position.Pools.Select(p => new StakeItemViewModel("TON", p.Pool.Address, p.Pool.Name, TonPoolDetail(p.Member),
            Coin(TonStakingClient.ToTon(p.Member.Staked), "TON"), p.Member.Staked > 0, p.Member.CanCollect)));
    }

    private string TonPoolDetail(TonPoolMember member) => string.Join(" · ", new[]
    {
        member.PendingDeposit > 0 ? string.Format(Loc.Instance["stake.tonQueued"], Coin(TonStakingClient.ToTon(member.PendingDeposit), "TON")) : null,
        member.PendingWithdraw > 0 ? string.Format(Loc.Instance["stake.tonLeaving"], Coin(TonStakingClient.ToTon(member.PendingWithdraw), "TON")) : null,
        member.Ready > 0 ? string.Format(Loc.Instance["stake.ready"], Coin(TonStakingClient.ToTon(member.Ready), "TON")) : null,
    }.Where(p => p is not null));

    private TonPoolStake? TonTargetPool() => _tonStake?.Pools.FirstOrDefault(p => p.Pool.Address == _stakeTarget);

    /// <summary>A pool's stake as the form shows it, rounded down so it is never more than is staked.</summary>
    private static decimal ShownTonStake(TonPoolStake pool) => Math.Floor(TonStakingClient.ToTon(pool.Member.Staked) * 1_000_000m) / 1_000_000m;

    private NearPoolStake? NearTargetPool() => _nearStake?.Pools.FirstOrDefault(p => p.Pool == _stakeTarget);

    /// <summary>A pool's stake as the form shows it: whole micro-NEAR, rounded down so it is never more than is staked.</summary>
    private static decimal ShownNearStake(NearPoolStake pool) => Math.Floor(NearTransactions.ToNear(pool.Staked) * 1_000_000m) / 1_000_000m;

    private readonly Dictionary<string, decimal> _stakeYield = new(StringComparer.Ordinal);

    /// <summary>
    /// "≈ 15.5%" from the network's own figures (see <see cref="StakingYield"/>), read once a session; a
    /// dash when the network did not give them — never a number typed into the wallet in its place.
    /// </summary>
    private async Task<string> StakeYieldLabelAsync(string symbol)
    {
        if (!_stakeYield.TryGetValue(symbol, out var percent))
        {
            decimal? read;
            try
            {
                read = symbol switch
                {
                    "TRX" => await _tronStaking.VoteYieldAsync(),
                    "SOL" => await _solStaking.YieldAsync(await _solStaking.ValidatorsAsync()),
                    "NEAR" => await _nearStaking.YieldAsync(),
                    "ADA" => await _adaStaking.YieldAsync(),
                    "DOT" => await _dotStaking.YieldAsync(),
                    _ => await _atomStaking.YieldAsync(),
                };
            }
            catch
            {
                read = null;
            }
            if (read is not { } known || known <= 0 || known > 100) return "—";
            _stakeYield[symbol] = percent = known;
        }
        return StakingYield.Format(percent, Fx.Culture);
    }

    private async Task ShowStakeYieldAsync(StakeChainViewModel chain) =>
        chain.Apr = await StakeYieldLabelAsync(chain.Symbol);

    /// <summary>Who a stake can go to, read once a session per network.</summary>
    private async Task<IReadOnlyList<StakeValidatorOption>> StakeValidatorsAsync(string symbol)
    {
        if (_validatorCache.TryGetValue(symbol, out var cached)) return cached;
        IReadOnlyList<StakeValidatorOption> list = symbol switch
        {
            "TRX" => (await _tronStaking.WitnessesAsync()).Select(w => new StakeValidatorOption(w.Address,
                SrName(w), string.Format(Loc.Instance["stake.srDetail"], w.Rank, w.Votes.ToString("N0", Fx.Culture)))).ToList(),
            "SOL" => (await _solStaking.ValidatorsAsync()).Select(v => new StakeValidatorOption(v.VoteAccount,
                Shorten(v.VoteAccount), string.Format(Loc.Instance["stake.valDetail"], v.Commission,
                    (SolanaRpc.ToSol(v.ActivatedLamports) / 1_000_000m).ToString("0.#", Fx.Culture) + "M SOL"))).ToList(),
            // A pool whose fee did not answer is left out: its price is unknown.
            "NEAR" => (await _nearStaking.PoolsAsync()).Where(p => p.FeePercent is <= 10m)
                .Select(p => new StakeValidatorOption(p.Id, p.Id,
                    string.Format(Loc.Instance["stake.valDetail"], p.FeePercent!.Value.ToString("0.#", Fx.Culture),
                        (NearTransactions.ToNear(p.Stake) / 1_000_000m).ToString("0.#", Fx.Culture) + "M NEAR"))).ToList(),
            "ADA" => (await _adaStaking.PoolsAsync())
                .Select(p => new StakeValidatorOption(p.Id, p.Ticker ?? Shorten(p.Id),
                    string.Format(Loc.Instance["stake.adaPoolDetail"], p.MarginPercent.ToString("0.##", Fx.Culture),
                        Coin(p.FixedCost / 1_000_000m, "ADA"),
                        (p.Stake / 1_000_000_000_000m).ToString("0.#", Fx.Culture) + "M ADA"))).ToList(),
            "DOT" => (await _dotStaking.PoolsAsync())
                .Select(p => new StakeValidatorOption(p.Id.ToString(CultureInfo.InvariantCulture), DotPoolTitle(p.Id, p.Name),
                    string.Format(Loc.Instance["stake.valDetail"], p.CommissionPercent.ToString("0.##", Fx.Culture),
                        (PolkadotSendRules.ToDot(p.Stake) / 1_000_000m).ToString("0.##", Fx.Culture) + "M DOT"))).ToList(),
            "TON" => (await _tonStaking.PoolsAsync())
                .Select(p => new StakeValidatorOption(p.Contract.Address, p.Contract.Name,
                    string.Format(Loc.Instance["stake.tonPoolDetail"], p.Terms.FeePercent.ToString("0.##", Fx.Culture),
                        Coin(TonStakingClient.ToTon(p.Terms.MinStake), "TON")))).ToList(),
            _ => (await _atomStaking.ValidatorsAsync()).Where(v => v.Commission <= 0.10m).Take(40)
                .Select(v => new StakeValidatorOption(v.Address, v.Moniker,
                    string.Format(Loc.Instance["stake.valDetail"], (v.Commission * 100).ToString("0.#", Fx.Culture),
                        (v.BondedAtom / 1_000_000m).ToString("0.#", Fx.Culture) + "M ATOM"))).ToList(),
        };
        if (list.Count > 0) _validatorCache[symbol] = list;
        return list;
    }

    private static string SrName(TronWitness w)
    {
        var url = w.Url.Replace("https://", "").Replace("http://", "").Replace("www.", "").TrimEnd('/');
        return string.IsNullOrWhiteSpace(url) ? Shorten(w.Address) : url.Length > 32 ? url[..32] + "…" : url;
    }

    /// <summary>Opens the action panel: "SOL|stake", "TRX|claim", "SOL|unstake|&lt;stake account&gt;"…</summary>
    [RelayCommand]
    private async Task OpenStakeAction(string? parameter)
    {
        var parts = (parameter ?? "").Split('|');
        if (parts.Length < 2) return;
        _stakeSymbol = parts[0];
        _stakeKind = parts[1];
        _stakeTarget = parts.Length > 2 ? parts[2] : string.Empty;
        _stakeQuote = null;
        StakeReview = string.Empty;
        StakeError = string.Empty;
        StakeResult = string.Empty;
        StakeAmount = string.Empty;
        StakePassword = string.Empty;
        StakeActionTitle = Loc.Instance[$"stake.title.{_stakeKind}"].Replace("{0}", _stakeSymbol);
        StakeNeedsValidator = _stakeKind == "stake";
        // Cardano delegates the whole balance: there is no amount to choose.
        StakeNeedsAmount = (_stakeKind == "stake" && _stakeSymbol != "ADA") || (_stakeKind == "unstake" && _stakeSymbol is "TRX" or "ATOM" or "NEAR" or "DOT" or "TON");
        StakeActionHint = Loc.Instance[$"stake.hint.{_stakeSymbol}.{_stakeKind}"];
        StakeActionOpen = true;

        StakeValidators.Clear();
        SelectedStakeValidator = null;
        if (StakeNeedsValidator)
        {
            // A Polkadot account is in one pool at a time: once in it, the only stake to add is to that pool.
            if (_stakeSymbol == "DOT" && _dotStake is { PoolId: { } mine } held)
                StakeValidators.Add(new StakeValidatorOption(mine.ToString(CultureInfo.InvariantCulture), DotPoolTitle(mine, held.PoolName), Loc.Instance["stake.dotCurrentPool"]));
            else
                foreach (var v in await StakeValidatorsAsync(_stakeSymbol)) StakeValidators.Add(v);
            SelectedStakeValidator = StakeValidators.FirstOrDefault();
            if (StakeValidators.Count == 0) StakeError = Loc.Instance["stake.noValidators"];
        }
        if (_stakeKind == "unstake" && _stakeSymbol == "ATOM" &&
            _atomStake?.Delegations.FirstOrDefault(d => d.Validator == _stakeTarget) is { } delegation)
            StakeAmount = delegation.StakedAtom.ToString("0.######", CultureInfo.InvariantCulture);
        if (_stakeKind == "unstake" && _stakeSymbol == "NEAR" && NearTargetPool() is { } pool)
            StakeAmount = ShownNearStake(pool).ToString("0.######", CultureInfo.InvariantCulture);
        if (_stakeKind == "unstake" && _stakeSymbol == "DOT" && _dotStake is { } dot)
            StakeAmount = ShownDotStake(dot).ToString("0.######", CultureInfo.InvariantCulture);
        if (_stakeKind == "unstake" && _stakeSymbol == "TON" && TonTargetPool() is { } tonPool)
            StakeAmount = ShownTonStake(tonPool).ToString("0.######", CultureInfo.InvariantCulture);
    }

    [RelayCommand]
    private void CloseStakeAction()
    {
        StakeActionOpen = false;
        _stakeQuote = null;
        StakeReview = string.Empty;
        StakePassword = string.Empty;
    }

    /// <summary>Fills the amount with everything that can be staked, leaving the fee.</summary>
    [RelayCommand]
    private void StakeMax()
    {
        if (_stakeKind == "unstake" && _stakeSymbol == "TRX" && _tronStake is { } t)
        {
            StakeAmount = (t.FrozenSun / (decimal)TronStaking.SunPerTrx).ToString("0.######", CultureInfo.InvariantCulture);
            return;
        }
        if (_stakeKind == "unstake" && _stakeSymbol == "NEAR" && NearTargetPool() is { } pool)
        {
            StakeAmount = ShownNearStake(pool).ToString("0.######", CultureInfo.InvariantCulture);
            return;
        }
        if (_stakeKind == "unstake" && _stakeSymbol == "DOT" && _dotStake is { } dot)
        {
            StakeAmount = ShownDotStake(dot).ToString("0.######", CultureInfo.InvariantCulture);
            return;
        }
        if (_stakeKind == "unstake" && _stakeSymbol == "TON" && TonTargetPool() is { } tonPool)
        {
            StakeAmount = ShownTonStake(tonPool).ToString("0.######", CultureInfo.InvariantCulture);
            return;
        }
        if (OwnAccount(_stakeSymbol) is not { } a) return;
        var reserve = _stakeSymbol switch { "SOL" => 0.01m, "TRX" => 2m, "NEAR" => 0.1m, "TON" => 0.4m, _ => 0.05m };   // TON: the pool's deposit fee, its receipt and gas
        var max = Math.Max(0, Unstaked(a) - reserve);
        StakeAmount = max.ToString("0.######", CultureInfo.InvariantCulture);
    }

    /// <summary>Builds the transaction and says in words what it will do.</summary>
    [RelayCommand]
    private async Task PrepareStakeAction()
    {
        if (RefuseWatchOnly()) return;   // nothing here can sign (H.5)
        StakeError = string.Empty;
        StakeResult = string.Empty;
        _stakeQuote = null;
        StakeReview = string.Empty;
        if (OwnAccount(_stakeSymbol) is not { } account) return;

        decimal amount = 0;
        if (StakeNeedsAmount && (!AmountInput.TryParse(StakeAmount, out amount) || amount <= 0))
        {
            StakeError = Loc.Instance["stake.badAmount"];
            return;
        }
        if (StakeNeedsValidator && SelectedStakeValidator is null)
        {
            StakeError = Loc.Instance["stake.pickValidator"];
            return;
        }

        IsStakeWorking = true;
        try
        {
            var (quote, error) = await BuildStakeQuoteAsync(account, amount);
            if (quote is null)
            {
                StakeError = error ?? Loc.Instance["stake.failed"];
                return;
            }
            _stakeQuote = quote;
            StakeReview = DescribeStake(quote, amount);
        }
        finally
        {
            IsStakeWorking = false;
        }
    }

    private async Task<(StakeQuote? Quote, string? Error)> BuildStakeQuoteAsync(WalletAccountViewModel account, decimal amount)
    {
        var validator = SelectedStakeValidator?.Id ?? string.Empty;
        switch (_stakeSymbol, _stakeKind)
        {
            case ("TRX", "stake"):
                if ((decimal)account.Amount < amount + 1m) return (null, Loc.Instance["stake.notEnough"]);
                return await _tronStaking.FreezeAsync(account.Address, amount);
            case ("TRX", "unstake"):
                if (_tronStake is null || amount * TronStaking.SunPerTrx > _tronStake.FrozenSun) return (null, Loc.Instance["stake.moreThanStaked"]);
                return await _tronStaking.UnfreezeAsync(account.Address, amount, TronResource.Energy);
            case ("TRX", "claim"):
                return await _tronStaking.ClaimAsync(account.Address, (_tronStake?.RewardSun ?? 0) / (decimal)TronStaking.SunPerTrx);
            case ("TRX", "withdraw"):
                return await _tronStaking.WithdrawAsync(account.Address, (_tronStake?.WithdrawableSun ?? 0) / (decimal)TronStaking.SunPerTrx);

            case ("SOL", "stake"):
                // The stake account's rent reserve (~0.0023 SOL) and the fee come on top of the amount.
                if ((decimal)account.Amount < amount + 0.003m) return (null, Loc.Instance["stake.notEnough"]);
                var position = _solStake ?? await _solStaking.PositionAsync(account.Address);
                if (position is null) return (null, Loc.Instance["stake.unread"]);
                return await _solStaking.StakeAsync(account.Address, amount, validator, position);
            case ("SOL", "unstake"):
                return _solStake?.Accounts.FirstOrDefault(a => a.Address == _stakeTarget) is { } toDeactivate
                    ? _solStaking.Deactivate(account.Address, toDeactivate)
                    : (null, Loc.Instance["stake.unread"]);
            case ("SOL", "withdraw"):
                return _solStake?.Accounts.FirstOrDefault(a => a.Address == _stakeTarget) is { } toWithdraw
                    ? _solStaking.Withdraw(account.Address, toWithdraw)
                    : (null, Loc.Instance["stake.unread"]);

            case ("NEAR", "stake"):
                return await _nearStaking.PrepareAsync(account.Address, _deriver.DeriveNearPublicKey(_unlockedMnemonic!),
                    NearStaking.DepositAndStake, validator, amount);
            case ("NEAR", "unstake"):
                if (NearTargetPool() is not { } inPool) return (null, Loc.Instance["stake.unread"]);
                if (amount > ShownNearStake(inPool)) return (null, Loc.Instance["stake.moreThanStaked"]);
                // Everything shown means everything held: no dust is left below the sixth decimal.
                return await _nearStaking.PrepareAsync(account.Address, _deriver.DeriveNearPublicKey(_unlockedMnemonic!),
                    amount == ShownNearStake(inPool) ? NearStaking.UnstakeAll : NearStaking.Unstake, inPool.Pool, amount);
            case ("NEAR", "withdraw"):
                return NearTargetPool() is { Withdrawable: true } ready
                    ? await _nearStaking.PrepareAsync(account.Address, _deriver.DeriveNearPublicKey(_unlockedMnemonic!),
                        NearStaking.WithdrawAll, ready.Pool, NearTransactions.ToNear(ready.Unstaked))
                    : (null, Loc.Instance["stake.unread"]);

            case ("ADA", "stake"):
                return await _adaStaking.DelegateAsync(account.Address, validator);
            case ("ADA", "claim"):
                return await _adaStaking.ClaimAsync(account.Address);
            case ("ADA", "unstake"):
                return await _adaStaking.StopAsync(account.Address);

            case ("DOT", "stake"):
                return await _dotStaking.StakeAsync(account.Address, uint.Parse(validator, CultureInfo.InvariantCulture), amount);
            case ("DOT", "claim"):
                return await _dotStaking.ClaimAsync(account.Address);
            case ("DOT", "unstake"):
                if (_dotStake is not { } inDotPool) return (null, Loc.Instance["stake.unread"]);
                if (amount > ShownDotStake(inDotPool)) return (null, Loc.Instance["stake.moreThanStaked"]);
                // Everything shown means everything held: no dust is left below the sixth decimal.
                return await _dotStaking.UnstakeAsync(account.Address, amount == ShownDotStake(inDotPool) ? null : amount);
            case ("DOT", "withdraw"):
                return await _dotStaking.WithdrawAsync(account.Address);

            case ("TON", "stake"):
                return await _tonStaking.StakeAsync(account.Address, validator, amount);
            case ("TON", "unstake"):
                if (TonTargetPool() is not { } inTonPool) return (null, Loc.Instance["stake.unread"]);
                if (amount > ShownTonStake(inTonPool)) return (null, Loc.Instance["stake.moreThanStaked"]);
                // Everything shown means everything held: no dust is left below the sixth decimal.
                return await _tonStaking.UnstakeAsync(account.Address, _stakeTarget, amount == ShownTonStake(inTonPool) ? null : amount);
            case ("TON", "withdraw"):
                return await _tonStaking.CollectAsync(account.Address, _stakeTarget);

            case ("ATOM", "stake") when (decimal)account.Amount < amount + 0.02m:
                return (null, Loc.Instance["stake.notEnough"]);
            case ("ATOM", _):
                var publicKey = _deriver.DeriveCosmosPublicKey(_unlockedMnemonic!).ToBytes();
                return _stakeKind switch
                {
                    "stake" => await _atomStaking.PrepareAsync(account.Address, publicKey, "stake", amount, validator,
                        [CosmosStaking.Delegate(account.Address, validator, CosmosStakingClient.Micro(amount))], amount),
                    "unstake" => await _atomStaking.PrepareAsync(account.Address, publicKey, "unstake", amount, _stakeTarget,
                        [CosmosStaking.Undelegate(account.Address, _stakeTarget, CosmosStakingClient.Micro(amount))], 0m),
                    "claim" when _atomStake is { Delegations.Count: > 0 } held => await _atomStaking.PrepareAsync(account.Address, publicKey,
                        "claim", held.Rewards, string.Join(", ", held.Delegations.Select(d => d.Validator)),
                        held.Delegations.Select(d => CosmosStaking.WithdrawReward(account.Address, d.Validator)).ToList(), 0m),
                    _ => (null, Loc.Instance["stake.failed"]),
                };
        }
        return (null, Loc.Instance["stake.failed"]);
    }

    private string DescribeStake(StakeQuote quote, decimal amount)
    {
        var to = SelectedStakeValidator?.Title ?? Shorten(quote.Counterparty);
        return (_stakeSymbol, _stakeKind) switch
        {
            ("TRX", "stake") => string.Format(Loc.Instance["stake.review.TRX.stake"], Coin(amount, "TRX"), to,
                ((_tronStake?.FrozenSun ?? 0) / TronStaking.SunPerTrx + (long)Math.Floor(amount)).ToString("N0", Fx.Culture)),
            ("SOL", "stake") => string.Format(Loc.Instance["stake.review.SOL.stake"], Coin(amount, "SOL"), to),
            ("ATOM", "stake") => string.Format(Loc.Instance["stake.review.ATOM.stake"], Coin(amount, "ATOM"), to),
            ("NEAR", "stake") => string.Format(Loc.Instance["stake.review.ATOM.stake"], Coin(amount, "NEAR"), to),
            ("ADA", "stake") when quote.Payload is AdaStakePayload ada => ada.Deposit > 0
                ? string.Format(Loc.Instance["stake.review.ADA.first"], Coin(quote.Amount, "ADA"), to, Coin(ada.Deposit / 1_000_000m, "ADA"), Coin(ada.Fee / 1_000_000m, "ADA"))
                : string.Format(Loc.Instance["stake.review.ADA.move"], Coin(quote.Amount, "ADA"), to, Coin(ada.Fee / 1_000_000m, "ADA")),
            ("DOT", "stake") when quote.Payload is DotStakePayload dot =>
                string.Format(Loc.Instance["stake.review.DOT.stake"], Coin(amount, "DOT"), to, dot.UnbondingEras, Coin(PolkadotSendRules.ToDot(dot.Fee), "DOT")),
            ("DOT", "unstake") when quote.Payload is DotStakePayload dot =>
                string.Format(Loc.Instance["stake.review.DOT.unstake"], Coin(quote.Amount, "DOT"), dot.UnbondingEras, Coin(PolkadotSendRules.ToDot(dot.Fee), "DOT")),
            ("TON", "stake") when quote.Payload is TonStakePayload ton =>
                string.Format(Loc.Instance["stake.review.TON.stake"], Coin(amount, "TON"), to, Coin(ton.Message.AmountTon, "TON"),
                    Coin(TonStakingClient.ToTon(ton.Terms.DepositFee), "TON"), Coin(TonStakingClient.ToTon(ton.Terms.ReceiptPrice), "TON")),
            ("TON", "unstake") when quote.Payload is TonStakePayload ton => ton.CycleEnds is { } ends
                ? string.Format(Loc.Instance["stake.review.TON.unstake"], Coin(quote.Amount, "TON"),
                    ends.ToLocalTime().ToString("d MMM HH:mm", Fx.Culture), Coin(ton.Message.AmountTon, "TON"), Coin(TonStakingClient.ToTon(ton.Terms.WithdrawFee), "TON"))
                : string.Format(Loc.Instance["stake.review.TON.unstakeNow"], Coin(quote.Amount, "TON"),
                    Coin(ton.Message.AmountTon, "TON"), Coin(TonStakingClient.ToTon(ton.Terms.WithdrawFee), "TON")),
            ("TON", "withdraw") when quote.Payload is TonStakePayload ton =>
                string.Format(Loc.Instance["stake.review.TON.withdraw"], Coin(quote.Amount, "TON"),
                    Coin(ton.Message.AmountTon, "TON"), Coin(TonStakingClient.ToTon(ton.Terms.WithdrawFee), "TON")),
            (_, "unstake") => string.Format(Loc.Instance[$"stake.review.{_stakeSymbol}.unstake"], Coin(quote.Amount, _stakeSymbol)),
            (_, "claim") => string.Format(Loc.Instance["stake.review.claim"], Coin(decimal.Round(quote.Amount, 6), _stakeSymbol)),
            _ => string.Format(Loc.Instance["stake.review.withdraw"], Coin(quote.Amount, _stakeSymbol)),
        };
    }

    /// <summary>Signs and sends the reviewed action, after the password when the wallet asks for it.</summary>
    [RelayCommand]
    private async Task ConfirmStakeAction()
    {
        if (RefuseWatchOnly()) return;   // nothing here can sign (H.5)
        if (_stakeQuote is not { } quote || _unlockedMnemonic is null || OwnAccount(_stakeSymbol) is not { } account) return;
        StakeError = string.Empty;
        if (TransportGateError() is { } routeError)
        {
            StakeError = routeError;
            return;
        }

        if (RequirePasswordForSend)
        {
            var typed = StakePassword ?? string.Empty;
            StakePassword = string.Empty;
            if (typed.Length == 0)
            {
                StakeError = Loc.Instance["send.passwordNeeded"];
                return;
            }
            try
            {
                var opened = await _vault.UnlockAsync(typed);
                if (!string.Equals(opened.Trim(), _unlockedMnemonic.Trim(), StringComparison.Ordinal))
                {
                    StakeError = Loc.Instance["send.passwordWrong"];
                    return;
                }
            }
            catch
            {
                StakeError = Loc.Instance["send.passwordWrong"];
                return;
            }
        }

        IsStakeWorking = true;
        _stakeQuote = null;
        try
        {
            var outcome = await SignStakeAsync(quote, account);
            var explorer = _stakeSymbol == "TON" ? $"https://tonviewer.com/{account.Address}" : outcome.TxId is null ? null : _stakeSymbol switch
            {
                "TRX" => $"https://tronscan.org/#/transaction/{outcome.TxId}",
                "SOL" => $"https://solscan.io/tx/{outcome.TxId}",
                "NEAR" => $"https://nearblocks.io/txns/{outcome.TxId}",
                "ADA" => $"https://cardanoscan.io/transaction/{outcome.TxId}",
                "DOT" => $"https://assethub-polkadot.subscan.io/extrinsic/{outcome.TxId}",
                _ => $"https://www.mintscan.io/cosmos/tx/{outcome.TxId}",
            };

            // TRON: the TRX is frozen; now every vote it gives goes to the chosen Super Representative.
            if (outcome.Ok && _stakeSymbol == "TRX" && _stakeKind == "stake" && SelectedStakeValidator is { } sr)
            {
                var votes = (_tronStake?.FrozenSun ?? 0) / TronStaking.SunPerTrx + (long)Math.Floor(quote.Amount);
                StakeResult = Loc.Instance["stake.tronVoting"];
                StakeOutcome? voted = null;
                for (var attempt = 0; attempt < 6 && voted is not { Ok: true }; attempt++)
                {
                    await Task.Delay(TimeSpan.FromSeconds(attempt == 0 ? 4 : 3));
                    var (voteQuote, voteError) = await _tronStaking.VoteAsync(account.Address, sr.Id, votes);
                    if (voteQuote is null)
                    {
                        voted = new StakeOutcome(false, null, voteError);
                        continue;
                    }
                    voted = await SignStakeAsync(voteQuote, account);
                }
                if (voted is not { Ok: true })
                    StakeError = string.Format(Loc.Instance["stake.voteFailed"], voted?.Error ?? "—");
            }

            if (outcome.Ok)
            {
                StakeResult = string.Format(Loc.Instance["stake.done"], outcome.TxId is { } id ? Shorten(id) : "—");
                PushActivity("Staked", _stakeSymbol, $"{Loc.Instance["stake.verb." + _stakeKind]} {Coin(quote.Amount, _stakeSymbol)}",
                    SelectedStakeValidator?.Title ?? Shorten(quote.Counterparty), "now", explorer);
                StakeReview = string.Empty;
                _ = RefreshLiveDataAsync();
                await Task.Delay(TimeSpan.FromSeconds(3));
                await RefreshStakingAsync();
            }
            else
            {
                StakeError = outcome.Error ?? Loc.Instance["stake.failed"];
                if (outcome.Unclear)
                    PushActivity("Staked", _stakeSymbol, $"{Loc.Instance["stake.verb." + _stakeKind]} {Coin(quote.Amount, _stakeSymbol)}",
                        Shorten(quote.Counterparty), "now", explorer, "Pending");
            }
        }
        catch (Exception ex)
        {
            StakeError = ex.Message;
        }
        finally
        {
            IsStakeWorking = false;
        }
    }

    private async Task<StakeOutcome> SignStakeAsync(StakeQuote quote, WalletAccountViewModel account)
    {
        switch (quote.Symbol)
        {
            case "TRX":
                return await _tronStaking.SignAndBroadcastAsync(quote, _deriver.DeriveTronKey(_unlockedMnemonic!));
            case "SOL":
                var priv = _deriver.DeriveSolanaPrivateKey(_unlockedMnemonic!);
                try
                {
                    return await _solStaking.SignAndBroadcastAsync(quote, account.Address, priv);
                }
                finally
                {
                    Array.Clear(priv);
                }
            case "NEAR":
                var seed = _deriver.DeriveNearPrivateKey(_unlockedMnemonic!);
                try
                {
                    return await _nearStaking.SignAndBroadcastAsync(quote, seed);
                }
                finally
                {
                    Array.Clear(seed);
                }
            case "ADA":
                var payment = AdaKeys.PaymentKey(_unlockedMnemonic!);
                var stake = AdaKeys.StakeKey(_unlockedMnemonic!);
                try
                {
                    return await _adaStaking.SignAndBroadcastAsync(quote, payment, stake);
                }
                finally
                {
                    Array.Clear(payment);
                    Array.Clear(stake);
                }
            case "TON":
                // A TON-native wallet signs with the TON-mnemonic seed, a BIP39 wallet with its derived key, as a send does.
                var tonKey = _isTonWallet ? TonMnemonic.ToSeed(_unlockedMnemonic!) : _deriver.DeriveTonPrivateKey(_unlockedMnemonic!);
                try
                {
                    return await _tonStaking.SignAndBroadcastAsync(quote, tonKey);
                }
                finally
                {
                    Array.Clear(tonKey);
                }
            case "DOT":
                using (var dotKey = _deriver.DeriveDotKeypair(_unlockedMnemonic!))
                    return await _dotStaking.SignAndBroadcastAsync(quote, dotKey);
            default:
                using (var key = _deriver.DeriveCosmosKey(_unlockedMnemonic!))
                    return await _atomStaking.SignAndBroadcastAsync(quote, key);
        }
    }
}
