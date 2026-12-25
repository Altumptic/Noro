# Feature tour

What Noro does, screen by screen — the long version of the README's feature list. What each chain can
do is in [12-coins-and-chains.md](12-coins-and-chains.md); how it is built, in [architecture.md](architecture.md).

The pictures are the app itself, drawn with a demonstration wallet: the balances, transfers and prices are made up.

- [Monero, Bitcoin and USDT in one vault](#monero-bitcoin-and-usdt-in-one-vault)
- [Tor is bundled, not assumed](#tor-is-bundled-not-assumed)
- [You choose which server sees your addresses](#you-choose-which-server-sees-your-addresses)
- [Security Center](#security-center)
- [Sending safely](#sending-safely)
- [Home](#home) · [Market](#market) · [History](#history)
- [Swaps](#swaps) · [Staking](#staking)
- [Themes and languages](#themes-and-languages)
- [What it costs](#what-it-costs)

---

## Monero, Bitcoin and USDT in one vault

Not a Monero wallet with Bitcoin bolted on, and not a Bitcoin wallet that shows XMR as "coming soon".
Eighteen chains share one encrypted vault — plus the Ethereum networks that use your `0x` address — and
every one of them can receive, show its balance, send and read its history.

Monero runs the real `monero-wallet-rpc` on your machine, over loopback, behind a random login, because no
explorer can compute a Monero balance for you. Bitcoin is a full HD wallet: native SegWit, every used
address found, coin control, Taproot coins from a restored wallet spent, PSBT, PayJoin and payments
to Silent Payments addresses (`sp1…`), where each payment lands on its own new address.

## Tor is bundled, not assumed

One switch. The wallet starts its own Tor client on port 9250 (or the next free port) — separate from a Tor
Browser you may already run — and routes balance lookups, price fetches and broadcasts through it, each
kind of request on a circuit of its own, so the exit that saw your address is not the one that sees you
spend from it. Names are resolved by Tor, never by your computer's DNS.

The **kill-switch** fails closed: when Tor-only is on, a request that cannot go through Tor does not go at
all, and the wallet brings Tor up by itself at launch so that never leaves you offline. The Android app
carries the same Tor; [Orbot](https://orbot.app) works too — see [the Android guide](guides/android.md).

## You choose which server sees your addresses

A wallet cannot read a chain by itself — it has to ask somebody, and on a transparent chain asking means
*saying the address*. Tor hides your IP; it does not un-send an address. So **Settings → Privacy** names
every server the wallet talks to and what each one learns, and lets you point a chain somewhere else — a
different company, or a node you run.

Two rules are enforced rather than suggested: a `.onion` node is never used without Tor and never silently
swapped for a clearnet one, and a plain `http://` endpoint is refused — choosing your own server *for
privacy* and then sending addresses in clear would be worse than not choosing.

Bitcoin and Litecoin can be read from your own Electrum server as well as an Esplora one:
[guides/own-server.md](guides/own-server.md).

## Security Center

<p align="center"><img src="assets/noro-desktop-security.png" width="80%" alt="Security Center"/></p>

It reads live settings and reports what is *actually* protecting the wallet right now. If Tor is off, it
says your IP is visible to every explorer you use. It does not flatter — and one button turns on every
protection it scores.

## Sending safely

- **Your password again** before anything is signed.
- **Privacy Radar** reads the transaction you are about to make and tells you what it would reveal
  on-chain — chiefly whether it links coins that were never connected, which is how chain analysis
  de-anonymises people. The analysis runs offline, on your own data, for you.
- **Address poisoning** — a look-alike of an address from your history, or one of your own — is flagged
  before you send; a destination on the wrong network is refused.
<p align="center"><img src="assets/noro-desktop-review.png" width="80%" alt="The review before a transfer"/></p>

- **A simulation** of the balance before and after, with the network fee named.
- An answer that never arrives is settled against the chain, **never offered as a retry** — a second send
  of "the same" payment pays twice.
- A **duress password** opens a decoy wallet.

## Home

<p align="center"><img src="assets/noro-desktop-wallet.png" width="80%" alt="The home screen"/></p>

The whole balance with its move over a day, the four actions, and the coins you hold as cards, biggest first; the
eye hides every figure. Balances show at once from the last read and refresh in the background; a balance that
could not be read says so rather than reading zero. Tap a coin for its page: chart, addresses and transfers.

## Market

<p align="center"><img src="assets/noro-desktop-chart.png" width="80%" alt="Market chart with candles"/></p>

An exchange chart: candles or a line, a volume band, the price axis on the right with the last price
tagged, a crosshair on both axes and the hovered candle's open, high, low and close — with KuCoin and Bybit
behind Binance, so it still draws over Tor.

**Price alerts**: open a coin, type a price, and the wallet tells you when it is reached. They are checked once a
minute against the prices the wallet reads anyway, only while Noro is open, and never leave the device.

## History

<p align="center"><img src="assets/noro-desktop-history.png" width="80%" alt="History"/></p>

Every event has its own icon, the list runs newest first under Today / Yesterday, and every transfer shows
what it is worth. History is read from the chains themselves, so transfers made before this wallet existed
show too, and for Bitcoin, Ethereum and TRON **Load older transactions** goes back a page at a time; private notes on transactions are encrypted; the list exports to CSV. A coin whose history cannot
be read is named, never shown as "no transactions".

## Swaps

<p align="center"><img src="assets/noro-desktop-swap.png" width="80%" alt="Swap"/></p>

Coins swap for one another, each on its own network, and always to your own address. The route is chosen
by trust and named before you pay: **THORChain** first (nobody holds your coins), then **NEAR Intents** (a
smart contract holds them for the swap and refunds you if it cannot be filled), and the **Exolix** exchange
last — the route for Monero, Nano, Decred and NEAR, which nothing decentralised reaches. Exolix holds the
coins for the minutes of the swap, and the screen says so in a warning colour. Details:
[guides/swap.md](guides/swap.md).

## Staking

TRX, SOL, ATOM, NEAR, ADA, DOT and TON stake from the wallet — freeze and vote on TRON, a stake account on Solana, a delegation on
the Cosmos Hub, a validator's pool on NEAR, a stake pool on Cardano, a nomination pool on Polkadot, a nominator pool on TON — each built, checked and signed here and confirmed with your password like a send. The
transaction TronGrid builds for TRON is decoded and compared with what you asked before it is signed.
Details: [guides/staking.md](guides/staking.md).

## Themes and languages

<table>
<tr>
<td><img src="assets/noro-desktop-welcome.png" alt="Welcome"/></td>
<td><img src="assets/noro-desktop-unlock.png" alt="Unlock"/></td>
</tr>
<tr>
<td><img src="assets/noro-desktop-receive.png" alt="Receive"/></td>
<td><img src="assets/noro-desktop-settings.png" alt="Settings"/></td>
</tr>
</table>

The default look is **Noro**: dark graphite, one blue, and serif figures. **Paper** is the light one in the
Altumptic style. There are **eight themes**, light and dark, and **five accent colours**; each combination is
checked for WCAG AA contrast. On a computer the interface size goes from 90 to 125 percent.

<table>
<tr>
<td align="center"><img src="assets/noro-desktop-wallet.png" alt="Noro"/><br/><sub>Noro · the default</sub></td>
<td align="center"><img src="assets/noro-theme-altumptic.png" alt="Paper"/><br/><sub>Paper · calm and light</sub></td>
</tr>
<tr>
<td align="center"><img src="assets/noro-theme-altumptic-dark.png" alt="Ink"/><br/><sub>Ink · dark, near black</sub></td>
<td align="center"><img src="assets/noro-theme-midnight.png" alt="Midnight"/><br/><sub>Midnight · deep blue-violet</sub></td>
</tr>
<tr>
<td align="center"><img src="assets/noro-theme-sand.png" alt="Sand"/><br/><sub>Sand · warm paper</sub></td>
<td align="center"><img src="assets/noro-theme-sage.png" alt="Sage"/><br/><sub>Sage · soft green</sub></td>
</tr>
<tr>
<td align="center"><img src="assets/noro-theme-snow.png" alt="Snow"/><br/><sub>Snow · clean white</sub></td>
<td align="center"><img src="assets/noro-theme-graphite.png" alt="Graphite"/><br/><sub>Graphite · neutral grey</sub></td>
</tr>
</table>

Six languages: English, Українська, Русский, 中文, Español, Deutsch — a test fails the build if one is
missing a string. Adding a language: [localization.md](localization.md); a theme: [theming.md](theming.md).

## What it costs

**Noro takes no cut of your transfers.** You pay the network's own miner or validator fee and nothing
else — no platform fee, no subscription, no withdrawal fee, no account. It is funded by
[GitHub Sponsors](https://github.com/sponsors/thefear078) and bounties for specific coins or features;
later, perhaps, a small spread on swaps, which are optional in a way a send is not. No advertising and no
tracking — those are the two things that would make everything else here untrue.

---

📖 Back to the [README](../README.md) · [Documentation index](INDEX.md)
