# Staking

Stake **TRX**, **SOL**, **ATOM**, **NEAR**, **ADA**, **DOT** and **TON** right inside the wallet. Every staking action is a real
transaction: built, checked and signed in this wallet, confirmed with your password like a send, and
written to **Activity**. Your coins are frozen, delegated or bonded on their own chain, and come back only to
your wallet. On NEAR and TON a pool's contract holds them meanwhile; see [Risks](#risks).

<!-- TOC -->
- [At a glance](#at-a-glance)
- [Stake](#stake)
- [Claim rewards](#claim-rewards)
- [Unstake and withdraw](#unstake-and-withdraw)
- [What the wallet checks for you](#what-the-wallet-checks-for-you)
- [Risks](#risks)
- [Other networks](#other-networks)
- [Questions](#questions)
<!-- /TOC -->

---

## At a glance

| | TRON (TRX) | Solana (SOL) | Cosmos Hub (ATOM) | NEAR | Cardano (ADA) | Polkadot (DOT) | TON |
|---|---|---|---|---|---|---|---|
| What staking is | Freeze TRX (Stake 2.0) and give its votes to a **Super Representative** | Move SOL into a **stake account** delegated to a **validator** | **Delegate** ATOM to a **validator** | Deposit NEAR into a **validator's staking pool**, under your account's name | **Delegate** the whole balance to a **stake pool**; the ADA does not move | Join a **nomination pool**; the DOT stays in your account, held for the pool | Send TON to a **Ton Whales nominator pool**, a contract that credits it to your address |
| Who you choose from | The 27 elected Super Representatives, by rank and votes | Validators that vote, commission ≤ 10%, by stake | Active validators, commission ≤ 10%, by stake | Pools of active validators, fee ≤ 10%, by stake | Registered pools, margin ≤ 10%, less than 95% full, by stake | Open pools, commission ≤ 10%, by stake | The Ton Whales pools open now, with their fee and smallest stake |
| Starts earning | After the vote | Next epoch (about 2 days) | Next block | Next epoch (about 7 hours) | First reward after about 15–20 days | Next era (about a day) | A next validation cycle; cycles are about a day and a half |
| Rewards | Claimed by you, once a day at most | Added to the stake automatically every epoch | Claimed by you, any time | Added to the stake automatically every epoch | Every 5 days; claimed by you, any time, and staked meanwhile | Claimed by you, any time | Added to the stake automatically every cycle |
| Getting out | Unfreeze → **14 days** → withdraw | Undelegate → end of the epoch → withdraw | Undelegate → **21 days** → back by itself | Unstake → **4 epochs, about 30 hours** → withdraw | Nothing is locked; **Unstake** ends it at once | Unstake → **the days the network sets** (2 or 28), shown before you sign → withdraw | Unstake → the end of the cycle → withdraw |
| Typical reward (approx.) | ~3–5% a year | ~6–7% a year | ~15–20% a year, before commission | Read from the network and shown on the card | Read from the network and shown on the card | Read from the network and shown on the card | Not shown: the pools publish no figure on chain |
| Fee | A little bandwidth per transaction | A few thousandths of a SOL; ~0.0023 SOL reserve, returned on withdraw | A few hundredths of an ATOM | Up to 0.07 NEAR must be free for gas; what is not used comes back | About 0.2 ADA per transaction; a 2 ADA deposit the first time, returned when you stop | Shown in the review | The pool's fee per deposit and per withdrawal, 0.2 TON each when this was written; the review shows it |

Rates are the networks' typical rewards, shown as a guide, not a promise.

## Stake

1. Open **Discover → Staking**. A card for each of TRON, Solana, Cosmos Hub, NEAR, Cardano, Polkadot and TON shows what is
   **available**, **staked** and earned as **rewards**.
2. Press **Stake** on the coin's card. A panel opens at the top:
   - **With** — pick a Super Representative or validator. Each line shows its rank or commission and
     how much is staked with it.
   - **Amount** — type it, or press **Max** (it leaves enough for the fees). Cardano asks for no amount: the
     whole balance is delegated.
3. Press **Review**. The wallet builds the transaction and says in plain words what it will do, for
   example: *"Freeze 100 TRX for energy, then give all 100 of your votes to poloniex.com."*
4. Type your wallet password (when **password before every send** is on, which it is by default) and
   press **Confirm and sign**.
5. The result shows below the panel, the action appears in **Activity** with an explorer link, and the
   card reads the position again a few seconds later.

**TRON is two transactions:** the freeze, then the vote. If the freeze succeeds and the vote does not
(for example, TronGrid was busy), the TRX stays frozen and yours — open **Stake** again and the vote
goes through. All of your votes go to the Super Representative you pick; votes cast before move to it
too.

## Claim rewards

- **TRON:** press **Claim** on the card when rewards are shown. TRON allows one claim every 24 hours.
- **Cosmos Hub:** press **Claim**; the rewards of every delegation come to the balance in one
  transaction.
- **Cardano:** press **Claim**; every reward earned so far comes to the balance in one transaction.
- **Polkadot:** press **Claim**. Unstaking pays the rewards out as well.
- **Solana, NEAR and TON:** nothing to claim — rewards are added to the stake each epoch or cycle.

## Unstake and withdraw

- **TRON:** **Unstake** and type how much to unfreeze. It stops earning at once and can be withdrawn
  **14 days** later: the card shows when, and **Withdraw** appears when the time has come.
- **Solana:** every stake account is listed under the card. **Unstake** on an account undelegates it;
  after the epoch ends it shows *inactive* and **Withdraw** moves everything in it — the reserve
  included — back to the wallet.
- **Cosmos Hub:** every delegation is listed under the card. **Unstake** on one (the amount is filled
  in, change it to unstake part). The ATOM stops earning and comes back to the balance by itself after
  **21 days**.
- **NEAR:** every pool is listed under the card. **Unstake** on one (the amount is filled in, change it to
  unstake part). About 30 hours later **Withdraw** moves it to the balance. Unstaking again from the same
  pool before you withdraw restarts the wait for all of it.
- **Cardano:** **Unstake** ends the delegation. The deposit and every reward come back in that same transaction.
  Rewards for the epochs still being counted are lost, so to change pools press **Stake** and pick another one
  instead.
- **Polkadot:** **Unstake** all of it or a part; what stays must be at least the smallest stake a pool takes. When the
  wait is over, **Withdraw** appears. An account can be in one pool at a time, so to change pools unstake
  everything and withdraw first.
- **TON:** every pool is listed under the card. **Unstake** on one (the amount is filled in, change it to unstake
  part). What the pool has not staked yet comes back at once; the rest is free when the validation cycle ends, and
  **Withdraw** then collects it. Both are messages to the pool, and it charges its withdrawal fee for each. While an
  unstake waits, the wallet will not add to that pool: a new deposit would cancel it.

## What the wallet checks for you

- **TRON:** TronGrid builds the transaction. Before signing, the wallet reads the bytes TronGrid
  returned and refuses unless they are exactly one contract of the expected kind, from this wallet, for
  the amount, resource and Super Representative you chose — and the id it signs is the SHA-256 of those
  very bytes. A server that built anything else gets a refusal, not a signature.
- **Solana:** the stake account is created at an address derived from your own key and a seed
  (`phobia-stake-0`, `-1`, …), so your one key creates, finds and controls it — there is no second key
  to lose. You are both its staker and its withdrawer, and there is no lockup.
- **Cosmos Hub:** the node simulates the transaction first to work out the gas, and the wallet checks
  just before signing that the account has not sent anything since the review.
- **NEAR:** the wallet builds the call itself and can make only four: stake, unstake an amount, unstake all
  and withdraw. It signs them only for an account ending in `.poolv1.near` or `.pool.near`, the names NEAR's own
  pool factories give out. The bytes are checked against three real mainnet transactions; the wallet's own
  first stake on mainnet has not been made yet.
- **Cardano:** the wallet builds the transaction itself. Its only output is your own address, so a delegation can
  spend nothing but the fee and the deposit. The five transactions it can make are checked byte for byte against
  Emurgo's cardano-serialization-lib; the wallet's own first delegation on mainnet has not been made yet.
- **Polkadot:** the wallet can make five calls: join a pool, add to the stake, claim, unstake and withdraw. Each is
  built from the running network's own description and refused if its shape changed; the node checks the signed
  transaction before it is sent. The calls match polkadot.js; the wallet's own first stake on mainnet has not been
  made yet.
- **TON:** the wallet can send a pool two messages, deposit and withdraw, and only to the six contracts listed at
  tonwhales.com. The pool pays only the address that made the deposit. Fees and the smallest stake are read from the
  contract before each review. If a pool refuses a message, the TON comes back less the network fee. The messages
  match @ton/core; the wallet's own first stake on mainnet has not been made yet.
- Everywhere: nothing is signed before you confirm, the password is checked against this wallet's own
  vault, and the route must pass the same Tor / proxy rules as any send.

## Risks

- **Locked time.** TRX takes 14 days and ATOM 21 days to come back; you cannot sell it meanwhile.
  NEAR takes about 30 hours. ADA is never locked. For DOT the network
  sets the wait: 28 days while people who stake can be slashed, 2 while they cannot. TON waits for the validation
  cycle to end; the review shows when that is planned.
- **Validator behaviour.** On the Cosmos Hub a validator that misbehaves can be *slashed*, and a small
  part of what is delegated to it is lost. Picking an established validator with a moderate commission
  reduces that risk. Solana, TRON, NEAR and Cardano do not slash delegators today.
- **A contract holds staked NEAR.** It sits in the validator's pool contract until you withdraw it.
- **A pool's validators can be slashed on Polkadot** while the network has slashing on for people who stake; the loss
  is shared by the pool's members.
- **A TON pool is a contract its operator can change.** The contract holds your TON while it is staked. The published
  source lets its owner replace the code until they give that up, and raise the fees at any time, so this rests on
  trusting Ton Whales more than the other networks rest on anyone. A validator's fine is shared by the pool.
- **Your Cardano governance vote is set to "abstain".** Cardano pays rewards only to accounts that have delegated
  their vote, so the wallet sets it with your first delegation. A vote you delegated earlier, in another wallet with
  the same phrase, is left as it is.
- **Rates change.** Rewards depend on the network and on the validator's commission.

## Other networks

Ethereum and Polygon are listed under **Other networks** with how staking works there.
Staking them from inside the wallet is not in this build yet.

## Questions

**Why does my SOL stake say "activating"?** Solana activates stakes at the start of the next epoch,
roughly every two days. It earns from then on.

**Why is "staked" lower than what I froze on TRON?** It is not: frozen TRX is shown as staked. Your
spendable TRX is lower by the same amount until you unfreeze and withdraw.

**Can I stake from a watched address?** No. Staking signs with your keys, so only the open wallet's own
TRON, Solana, Cosmos, NEAR, Cardano, Polkadot and TON accounts can stake.

---

📖 [User guides](README.md) · [Documentation Index](../INDEX.md)
