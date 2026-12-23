using System.Text.Json;
using Umbrella.Wallet.Core.Cardano;
using Umbrella.Wallet.Core.Derivation;
using Umbrella.Wallet.Infrastructure.Network;

namespace Umbrella.Wallet.Core.Tests;

/// <summary>
/// Cardano staking (roadmap P1.2). The five transactions the wallet can make are pinned to Emurgo's
/// cardano-serialization-lib 17.0.0 for the all-zero test phrase: the body, its hash, and both signatures.
/// The library writes sets with the optional CBOR tag 258; it was asked to hash and sign the untagged form
/// this wallet sends, and it read each finished transaction back as the same certificates and withdrawals.
/// </summary>
public sealed class AdaStakingTests
{
    private const string Mnemonic = Bip39MnemonicServiceTests.FixedTwentyFourWordMnemonic;
    private const ulong Deposit = 2_000_000, Rewards = 1_500_000, Input = 10_000_000, Fee = 200_000;

    private static readonly string Self = AdaKeys.BaseAddress(Mnemonic);
    private static readonly byte[] Key = AdaStaking.StakeKeyHash(Self);
    private const string PoolId = "pool1yg3zyg3zyg3zyg3zyg3zyg3zyg3zyg3zyg3zyg3zyg3zyczjpls";
    private static readonly byte[] Pool = AdaStaking.DecodePool(PoolId);

    /// <summary>Per transaction: body, hash, and everything after the body (witnesses, valid flag, no metadata).</summary>
    private static readonly Dictionary<string, (string Body, string Hash, string Signed)> Reference = new()
    {
        ["first"] = ("a5008182582011111111111111111111111111111111111111111111111111111111111111110001818258390100b7847c89d5721592fc0cc8932f50a8f8258b39b93861140a1b99fbc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a007704c0021a00030d40031a05f5e1000481850d8200581cc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce203446581c2222222222222222222222222222222222222222222222222222222281021a001e8480",
            "48d29a9d387c4fd956f3239417e0f7499c5b37929a64c6deecf11a537f84743a",
            "a1008282582063c5d69570349e4233a0575811464f0e8a3fd329abe76e9bdc3d3f1b959821795840d8f5cb5e1ce9df211813d9199b8db93c1c9ff6201be6373c656f309253116b36200f7b87e3c11a0b5bc8fd57de3c2ec930ad6cf063fadd6be775b5c40515b908825820366598ec425ab8140830c4b5f91716d0f7b113fd7013ef3c90487e9dd1535437584077049e6ec54118c16e74ac8c07d01fe0dd00aaf1262cb235dcab32e94076e2befc2c9c7326a12daf38d84ee33b039b6a0e013cb5e151a552155d74a2eec64005f5f6"),
        ["move"] = ("a5008182582011111111111111111111111111111111111111111111111111111111111111110001818258390100b7847c89d5721592fc0cc8932f50a8f8258b39b93861140a1b99fbc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a00958940021a00030d40031a05f5e100048183028200581cc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce203446581c22222222222222222222222222222222222222222222222222222222",
            "cb45aeaf59eb43b7b837786371031b01e0402e0db3402282d514ab8fadbae9fa",
            "a1008282582063c5d69570349e4233a0575811464f0e8a3fd329abe76e9bdc3d3f1b959821795840cc7df3c08b0feccaa70080ef879857469da1c0b1135f94a2fa57502a05ca602c7d4974cd77603bc6e7744259346ed7d649f1bc1ad665847346b9bcc0eb880000825820366598ec425ab8140830c4b5f91716d0f7b113fd7013ef3c90487e9dd15354375840e2a7631f6f0a685bba85aa82470f0500246c7ebc807f15cd166b73f093c9cdeb7cff08135e3fff91f4a1d6d3e3e6f4b79676d83cad914adc6f1bf1865ba12f02f5f6"),
        ["movevote"] = ("a5008182582011111111111111111111111111111111111111111111111111111111111111110001818258390100b7847c89d5721592fc0cc8932f50a8f8258b39b93861140a1b99fbc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a00958940021a00030d40031a05f5e1000481840a8200581cc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce203446581c222222222222222222222222222222222222222222222222222222228102",
            "e698dded59227200440bdcbc6c3bb18249d2537a5ec79660ad5be7ddc3d58501",
            "a1008282582063c5d69570349e4233a0575811464f0e8a3fd329abe76e9bdc3d3f1b95982179584023a6c191cf0cf8e485ae1b9983361086204f4a8d53e0e0e4f8932fca0350ecb9fd7c9e4b6be5e9ac2e344c0b8deffd59b6e4a768107d2f97a3282087c3aae508825820366598ec425ab8140830c4b5f91716d0f7b113fd7013ef3c90487e9dd15354375840fe130fce7ed09b17139d6f213da37ded13f471471c3c5e2e9ac58610cbaf78aa6c63581af4897882733c1bb5f9027a8b42e2ba49f5c82eccdd1e472839ed810ef5f6"),
        ["claim"] = ("a5008182582011111111111111111111111111111111111111111111111111111111111111110001818258390100b7847c89d5721592fc0cc8932f50a8f8258b39b93861140a1b99fbc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a00ac6ca0021a00030d40031a05f5e10005a1581de1c2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a0016e360",
            "9bbb84d20922910fabcb269ae3e7ef2f0c9631821ad6108c02ba77f55a9b5475",
            "a1008282582063c5d69570349e4233a0575811464f0e8a3fd329abe76e9bdc3d3f1b959821795840aa7e6b8358da2a33240e390b9f35921c7dbf7788433759b0d20eb49ef4e66725c1c8ca53bb2574caca8dc032aae7e386042184d50f8ff31ec26b874a1ea8f207825820366598ec425ab8140830c4b5f91716d0f7b113fd7013ef3c90487e9dd15354375840e4e7cf4d3fce43c142073998bfd247f4471644ebd99709d5a4884f661e458b91a3eedd94a613704d00ceaa27a5ac757ec8ffa5426b2aaf30b6b5b2ff49baeb0bf5f6"),
        ["stop"] = ("a6008182582011111111111111111111111111111111111111111111111111111111111111110001818258390100b7847c89d5721592fc0cc8932f50a8f8258b39b93861140a1b99fbc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a00caf120021a00030d40031a05f5e100048183088200581cc2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a001e848005a1581de1c2f45a16a6685616e566c00fc081fe59f8bd7ab679ee15e9ce2034461a0016e360",
            "37fc8591d57ce5f39067253b88a0deb0873306370f3a50e284449accaa2aac1d",
            "a1008282582063c5d69570349e4233a0575811464f0e8a3fd329abe76e9bdc3d3f1b959821795840aca61594f678a7d3ac1fa4793e20a6a9f6fdc353ea4adf00391cf655b397bed7297c1c2716b5ff91dc63965bb9f803246977032dc9a715893e4b62ae52701909825820366598ec425ab8140830c4b5f91716d0f7b113fd7013ef3c90487e9dd15354375840f926ea16c28b3f5e045b6074c6d5e6f85a2ea6620cb84e0ec391c79a2c2f749f9775c3a31ec5ef73f4ebac934d87149e4b2c1ba42fb0374fa536f1eba5045e09f5f6"),
    };

    private static string Hex(byte[] b) => Convert.ToHexString(b).ToLowerInvariant();

    private static AdaTransfer.Withdrawal AllRewards => new(AdaStaking.RewardAccount(Key), Rewards);

    private static (AdaStaking.Certificate? Certificate, AdaTransfer.Withdrawal? Withdrawal, ulong Change) Case(string name) => name switch
    {
        "first" => (AdaStaking.RegisterAndDelegate(Key, Pool, Deposit), null, Input - Fee - Deposit),
        "move" => (AdaStaking.Delegate(Key, Pool), null, Input - Fee),
        "movevote" => (AdaStaking.DelegateAndAbstain(Key, Pool), null, Input - Fee),
        "claim" => (null, AllRewards, Input + Rewards - Fee),
        _ => (AdaStaking.Deregister(Key, Deposit), AllRewards, Input + Rewards + Deposit - Fee),
    };

    [Theory]
    [InlineData("first")]
    [InlineData("move")]
    [InlineData("movevote")]
    [InlineData("claim")]
    [InlineData("stop")]
    public void Each_transaction_matches_cardano_serialization_lib(string name)
    {
        var (certificate, withdrawal, change) = Case(name);
        var body = AdaTransfer.BuildBody(
            [new AdaTransfer.TxInput(Enumerable.Repeat((byte)0x11, 32).ToArray(), 0)],
            [new AdaTransfer.TxOutput(AdaTransfer.DecodeAddress(Self), change)], Fee, 100_000_000, certificate, withdrawal);
        var hash = AdaTransfer.HashBody(body);
        byte[] payment = AdaKeys.PaymentKey(Mnemonic), stake = AdaKeys.StakeKey(Mnemonic);
        var signed = AdaTransfer.BuildSignedTx(body,
        [
            (AdaKeys.PublicKey(payment), AdaTransfer.Sign(payment, hash)),
            (AdaKeys.PublicKey(stake), AdaTransfer.Sign(stake, hash)),
        ]);

        var expected = Reference[name];
        Assert.Equal(expected.Body, Hex(body));
        Assert.Equal(expected.Hash, Hex(hash));
        Assert.Equal("84" + expected.Body + expected.Signed, Hex(signed));
    }

    [Fact]
    public void The_stake_address_and_key_belong_to_the_receive_address()
    {
        Assert.Equal("stake1u8p0gksk5e59v9h9vmqqlsyplevl30t6keu7u90fecsrg3sv33m94", AdaStaking.StakeAddress(Self));
        Assert.Equal(Key, AdaKeys.KeyHash(AdaKeys.PublicKey(AdaKeys.StakeKey(Mnemonic))));
    }

    [Fact]
    public void A_mistyped_pool_id_is_refused()
    {
        Assert.Throws<FormatException>(() => AdaStaking.DecodePool(PoolId[..^1] + "q"));
        Assert.Throws<FormatException>(() => AdaStaking.DecodePool(AdaStaking.StakeAddress(Self)));   // valid bech32, not a pool
        Assert.Throws<FormatException>(() => AdaStaking.StakeKeyHash(AdaStaking.StakeAddress(Self)));
    }

    // ---- inputs, fee and change ----------------------------------------------------------------------

    private static CardanoTransactionSender.Utxo Coin(byte id, ulong value) => new(Enumerable.Repeat(id, 32).ToArray(), 0, value);

    [Theory]
    [InlineData("first", Deposit, 0UL, 0UL)]
    [InlineData("move", 0UL, 0UL, 0UL)]
    [InlineData("claim", 0UL, 0UL, Rewards)]
    [InlineData("stop", 0UL, Deposit, Rewards)]
    public void Every_lovelace_is_accounted_for_and_the_fee_covers_the_size(string name, ulong deposit, ulong refund, ulong rewards)
    {
        var (certificate, withdrawal, _) = Case(name);
        var self = AdaTransfer.DecodeAddress(Self);
        var tx = CardanoStakingClient.Balance([Coin(1, 1_200_000), Coin(2, 2_500_000)], self, 100_000_000, certificate, withdrawal, deposit, refund);

        Assert.NotNull(tx);
        var spent = tx.Value.Body[2..].AsSpan().IndexOf(Enumerable.Repeat((byte)1, 32).ToArray()) >= 0 ? 3_700_000UL : 2_500_000UL;
        Assert.Equal(spent + refund + rewards, tx.Value.Change + tx.Value.Fee + deposit);
        var size = AdaTransfer.BuildSignedTx(tx.Value.Body, [(new byte[32], new byte[64]), (new byte[32], new byte[64])]).Length;
        Assert.True(tx.Value.Fee >= 155_381UL + 44UL * (ulong)size);
        Assert.True(tx.Value.Fee < 200_000);          // and is not padded
        Assert.True(tx.Value.Change >= 1_000_000);    // an output below the network's minimum would be refused
    }

    [Fact]
    public void Too_little_ADA_for_the_deposit_builds_nothing()
    {
        var self = AdaTransfer.DecodeAddress(Self);
        var register = AdaStaking.RegisterAndDelegate(Key, Pool, Deposit);
        Assert.Null(CardanoStakingClient.Balance([Coin(1, 3_100_000)], self, 1, register, null, Deposit, 0));
        Assert.NotNull(CardanoStakingClient.Balance([Coin(1, 3_300_000)], self, 1, register, null, Deposit, 0));
        Assert.Null(CardanoStakingClient.Balance([], self, 1, null, AllRewards, 0, 0));   // rewards alone cannot pay: an input is required
    }

    [Fact]
    public async Task Another_wallets_stake_key_does_not_sign()
    {
        var quote = new StakeQuote("ADA", "claim", 1.5m, PoolId, new AdaStakePayload([0xA0], Key, Fee, 0, 0));
        var outcome = await new CardanoStakingClient().SignAndBroadcastAsync(quote, AdaKeys.PaymentKey(Mnemonic), AdaKeys.PaymentKey(Mnemonic));
        Assert.False(outcome.Ok);
        Assert.False(outcome.Unclear);
        Assert.Contains("does not match", outcome.Error);
    }

    // ---- what Koios answers ----------------------------------------------------------------------------

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement;

    [Fact]
    public void An_account_reads_as_Koios_describes_it()
    {
        Assert.Equal(AdaStakePosition.None, CardanoStakingClient.ParseAccount(Json("[]")));   // never seen: really not staking

        var staking = CardanoStakingClient.ParseAccount(Json($$"""
            [{"stake_address":"stake1u8","status":"registered","delegated_drep":"drep_always_abstain","delegated_pool":"{{PoolId}}",
              "total_balance":"11500000","utxo":"10000000","withdrawable_balance":"1500000","deposit":"2000000"}]
            """));
        Assert.Equal(new AdaStakePosition(true, PoolId, true, 10_000_000, 1_500_000, 2_000_000), staking);

        var stopped = CardanoStakingClient.ParseAccount(Json("""
            [{"status":"not registered","delegated_drep":null,"delegated_pool":null,"utxo":"10000000","withdrawable_balance":"0","deposit":"0"}]
            """));
        Assert.Equal(new AdaStakePosition(false, null, false, 10_000_000, 0, 0), stopped);

        // A missing figure is unknown, not zero.
        Assert.Null(CardanoStakingClient.ParseAccount(Json("""[{"status":"registered","utxo":"1","deposit":"2000000"}]""")));
        Assert.Null(CardanoStakingClient.ParseAccount(Json("""{"error":"x"}""")));
    }

    [Fact]
    public void Pools_that_are_retiring_or_incomplete_are_left_out()
    {
        var pools = CardanoStakingClient.ParsePools(Json("""
            [{"pool_id_bech32":"pool1a","ticker":"AAA","margin":0.025,"fixed_cost":"170000000","active_stake":"60000000000000","pool_status":"registered","retiring_epoch":null},
             {"pool_id_bech32":"pool1b","ticker":null,"margin":0,"fixed_cost":"340000000","active_stake":"1","pool_status":"registered","retiring_epoch":null},
             {"pool_id_bech32":"pool1c","ticker":"CCC","margin":0,"fixed_cost":"340000000","active_stake":"1","pool_status":"registered","retiring_epoch":600},
             {"pool_id_bech32":"pool1d","ticker":"DDD","margin":0,"fixed_cost":"340000000","active_stake":null,"pool_status":"registered","retiring_epoch":null}]
            """));
        Assert.Equal(["pool1a", "pool1b"], pools.Select(p => p.Id));
        Assert.Equal(2.5m, pools[0].MarginPercent);
        Assert.Null(pools[1].Ticker);

        var full = CardanoStakingClient.ParseSaturation(Json("""[{"pool_id_bech32":"pool1a","live_saturation":94.52},{"pool_id_bech32":"pool1b","live_saturation":null}]"""));
        Assert.Equal(94.52m, full["pool1a"]);
        Assert.False(full.ContainsKey("pool1b"));
    }

    [Fact]
    public void The_yield_comes_from_the_newest_epoch_with_known_rewards()
    {
        // 9.0M ADA of rewards on 21.9B ADA in one five-day epoch.
        var yield = CardanoStakingClient.YieldFrom(Json("""
            [{"epoch_no":602,"active_stake":"21900000000000000","total_rewards":null},
             {"epoch_no":601,"active_stake":"21900000000000000","total_rewards":"0"},
             {"epoch_no":600,"active_stake":"21900000000000000","total_rewards":"9000000000000"}]
            """));
        Assert.Equal(3.00m, yield);
        Assert.Null(CardanoStakingClient.YieldFrom(Json("[]")));
    }

    [Fact]
    public void Coins_that_carry_tokens_are_not_spent()
    {
        var utxos = CardanoTransactionSender.ParseUtxos(Json($$"""
            {"utxo_set":[
              {"tx_hash":"{{new string('1', 64)}}","tx_index":0,"value":"5000000","asset_list":[]},
              {"tx_hash":"{{new string('2', 64)}}","tx_index":1,"value":"1500000","asset_list":[{"policy_id":"aa","asset_name":"bb","quantity":"1"}]}]}
            """));
        Assert.Equal(5_000_000UL, Assert.Single(utxos).Value);
    }
}
