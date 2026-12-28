> [!WARNING]
> **Support for Noro ends on 31 December 2026.** After that day there are no new versions and no
> security fixes. The code stays under the [MIT license](LICENSE). [What ends and why](https://altumptic.com/2027#tools).
>
> **If you use it:** send your funds to a wallet that is still maintained, and keep your 24-word recovery
> phrase offline until the old addresses are empty. Sending is safer than only importing the phrase, because
> wallets do not all derive the same addresses.

<div align="center">

<img src="docs/assets/readme-banner-noro.png" width="100%" alt="Noro — crypto wallet by Altumptic"/>

# Noro

*Formerly Phobia Wallet (and Umbrella Wallet before 4.10.0). Same wallet, same keys, same data — a new name and a new look.*

### Open-source, non-custodial privacy wallet with Tor built in

**18 blockchains in one encrypted vault — Monero as a full wallet — on Windows, Linux and Android.**<br/>
No account · no email · no KYC · no tracking · no fee on your transfers.<br/>
An [Altumptic](https://altumptic.com/products/noro) project · [security design notes](https://altumptic.com/research/phobia-wallet-security-design) · [Strata, the security standard](https://altumptic.com/standards)

[![CI](https://github.com/Altumptic/Noro/actions/workflows/ci.yml/badge.svg)](https://github.com/Altumptic/Noro/actions/workflows/ci.yml)
[![CodeQL](https://github.com/Altumptic/Noro/actions/workflows/codeql.yml/badge.svg)](https://github.com/Altumptic/Noro/actions/workflows/codeql.yml)
[![Semgrep](https://github.com/Altumptic/Noro/actions/workflows/semgrep.yml/badge.svg)](https://github.com/Altumptic/Noro/actions/workflows/semgrep.yml)
[![OpenSSF Scorecard](https://api.securityscorecards.dev/projects/github.com/Altumptic/Noro/badge)](https://scorecard.dev/viewer/?uri=github.com/Altumptic/Noro)
[![Release](https://img.shields.io/github/v/release/Altumptic/Noro?include_prereleases&label=release&color=1677F2)](https://github.com/Altumptic/Noro/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-1677F2)](LICENSE)
[![Altumptic PSB: class A](https://img.shields.io/badge/Altumptic%20PSB-class%20A-1677F2)](docs/PSB.md)
[![Audit: none yet](https://img.shields.io/badge/external%20audit-none%20yet-8A8A8A)](AUDIT_STATUS.md)
![Version](https://img.shields.io/badge/version-4.10.4-2F6BEF)
![Tests](https://img.shields.io/badge/tests-2%2C000%2B%20offline-7DCF8F)

![Windows](https://img.shields.io/badge/Windows-ready-1677F2?logo=windows&logoColor=white)
![Linux](https://img.shields.io/badge/Linux-ready-1677F2?logo=linux&logoColor=white)
![Android](https://img.shields.io/badge/Android-beta-1677F2?logo=android&logoColor=white)
![Tor](https://img.shields.io/badge/Tor-bundled-1677F2?logo=torproject&logoColor=white)
![Monero](https://img.shields.io/badge/Monero-full%20wallet-F26822?logo=monero&logoColor=white)

**[⬇ Download 4.10.4](https://github.com/Altumptic/Noro/releases/tag/v4.10.4)** ·
[Verify a download](docs/BUILD_VERIFY.md) ·
[Build from source](#build-from-source) ·
[Feature tour](docs/FEATURES.md) ·
[Security](SECURITY.md) ·
[Security baseline](docs/PSB.md) ·
[Docs](docs/INDEX.md) ·
[Telegram](https://t.me/NoroStat)

<br/>

<img src="docs/assets/noro-desktop-wallet.png" width="88%" alt="Noro — the wallet home on a desktop"/>

</div>

> [!NOTE]
> **Umbrella Wallet and Phobia Wallet are now Noro** — same code, same keys, same encrypted vault. A 4.10 beta
> finds this release by itself. A 4.9.0 copy has no updater: install 4.10.0 over it, and the vault and settings
> stay. Android is still marked beta. An Android copy installed before 7 October 2026 needs
> one reinstall ([why](docs/guides/android.md#updating)).

> [!IMPORTANT]
> **Updating from Beta 6 or older, or from 4.9.0:** 4.10.0 deletes the records older versions kept in plain text
> instead of carrying them over, so a duress decoy can never be given the real wallet's history. History and
> balances are read again from the chains; **the activity log, unfinished swaps and watched addresses start
> empty.** Note any swap in progress and the addresses you watch before you update.
> ([why](CHANGELOG.md))

**New here?** Three pages are enough to start: [what it does](docs/FEATURES.md) ·
[how to check a download](docs/BUILD_VERIFY.md) · [the honest part](#the-honest-part) (what it does not do).

## Why Noro

<table>
<tr>
<td width="33%" valign="top">

### 🔐 Your keys, your device
The 24-word seed is made and encrypted on your device (Argon2id → AES-256-GCM) and never leaves it. There
is no account and no server that knows you exist — nobody can freeze, seize or "recover" your funds.

</td>
<td width="33%" valign="top">

### 🧅 Tor in the box
One switch starts a bundled Tor client. A kill-switch fails closed, every kind of request gets its own
circuit, and names never touch your DNS. The app tells you which server learns what.

</td>
<td width="33%" valign="top">

### 🪙 One vault, 18 chains
Bitcoin, Ethereum and every ERC-20, Monero as a real wallet, USDT on TRON, Solana, XRP and more — each one
can receive, send, show its balance and read its history.

</td>
</tr>
</table>

## Key features

**Privacy**
- Bundled **Tor** with a fail-closed kill-switch and a separate circuit per purpose — on the phone too.
- **Settings → Privacy** lists every server the wallet contacts and what it learns; point any chain at your own node.
- **Privacy Radar** shows, before you send, what the transaction would reveal on-chain — analysed offline.
- No telemetry, no analytics, no crash reports. Nothing about you leaves the device.

**Security**
- Encrypted vault; your password again before every send; auto-lock; seed screens hidden from screenshots.
- Warnings for **address poisoning**, wrong-network addresses and look-alikes of your own; a **duress password**, and a **panic password** that erases this device’s wallets when typed at unlock.
- One amount box with its unit on it, a review that puts warnings first, and a receipt for every send;
  an unclear broadcast is settled against the chain — never offered as a retry that would pay twice.
- Signed, attested releases with an SBOM; the code that derives keys and signs **rebuilds byte for byte**;
  an update is refused unless the project signed it.

**Money**
- **Monero** through the real `monero-wallet-rpc` on your machine; Bitcoin with coin control, Taproot, PSBT and PayJoin.
- Tokens: every **ERC-20, TRC-20, SPL** (Token-2022 too) and TON jetton you hold.
- **Swaps** between any coins, each on its own network, to your own address — the route named before you pay.
- **Staking** for TRX, SOL, ATOM, NEAR, ADA, DOT and TON, signed in the wallet (the last four have not yet been sent on mainnet from this wallet; see the changelog). **No platform fee**, ever.

**Every day**
- An exchange-style market chart, a history of transfers with fiat values
  and the whole history the wallet has read, CSV export, encrypted notes on transfers and names for addresses.
- **Watch-only wallets** from descriptors or `zpub` keys, with no phrase on the machine; payments go out as PSBTs to sign elsewhere.
- 8 themes and 5 accent colours, 6 languages, separate desktop and phone layouts.

See all of it, screen by screen, in the **[feature tour](docs/FEATURES.md)**.

## Screenshots

The app itself, drawn with a **demonstration wallet**: the balances, transfers and prices are made up. More screens in
the [feature tour](docs/FEATURES.md); the look in one place: [docs/NORO-DESIGN.md](docs/NORO-DESIGN.md).

<table>
<tr>
<td width="50%"><img src="docs/assets/noro-desktop-review.png" alt="Noro — review before a transfer"/><br/><sub><b>Review</b> — what changes in your balance, and what Noro checked</sub></td>
<td width="50%"><img src="docs/assets/noro-desktop-security.png" alt="Noro — Security Center"/><br/><sub><b>Security Center</b> — what protects the wallet right now</sub></td>
</tr>
<tr>
<td width="50%"><img src="docs/assets/noro-desktop-chart.png" alt="Noro — market chart"/><br/><sub><b>Market</b> — candles, volume and the price axis</sub></td>
<td width="50%"><img src="docs/assets/noro-desktop-receive.png" alt="Noro — receive"/><br/><sub><b>Receive</b> — every address with its network named</sub></td>
</tr>
</table>

<p align="center">
<img src="docs/assets/noro-phone-wallet.png" width="22%" alt="Phone — wallet home"/>
<img src="docs/assets/noro-phone-review.png" width="22%" alt="Phone — review before a transfer"/>
<img src="docs/assets/noro-phone-swap.png" width="22%" alt="Phone — swap"/>
<img src="docs/assets/noro-phone-market.png" width="22%" alt="Phone — market"/>
<br/><sub>The same wallet on Android, with its own Tor and Monero service · <a href="docs/FEATURES.md#themes-and-languages">themes</a></sub>
</p>

## Supported coins

Every row in the wallet prints the network under the coin name — sending on the wrong network is the
most common way people lose money.

| Coin | Receive | Balance | Send | History | Swap | Notes |
|---|:---:|:---:|:---:|:---:|:---:|---|
| Bitcoin (BTC) | ✅ | ✅ | ✅ | ✅ | ✅ | native SegWit, full HD scan, coin control, PSBT, PayJoin |
| Ethereum (ETH) | ✅ | ✅ | ✅ | ✅ | ✅ | + every ERC-20 at the same address, fee in ETH |
| Litecoin (LTC) | ✅ | ✅ | ✅ | ✅ | ✅ | native SegWit, full HD scan |
| Dogecoin (DOGE) | ✅ | ✅ | ✅ | ✅ | ✅ | |
| Bitcoin Cash (BCH) | ✅ | ✅ | ✅ | ✅ | ✅ | CashAddr |
| Monero (XMR) | ✅ | ✅ | ✅ | ✅ | ✅ | local `monero-wallet-rpc`, loopback only |
| Solana (SOL) | ✅ | ✅ | ✅ | ✅ | ✅ | + SPL tokens, Token-2022 when its extensions allow |
| TRON (TRX) | ✅ | ✅ | ✅ | ✅ | ✅ | + every TRC-20 at the same address |
| USDT (TRC-20) | ✅ | ✅ | ✅ | ✅ | ✅ | same address as TRX; fee paid in TRX |
| TON | ✅ | ✅ | ✅ | ✅ | 🟡 | wallet v4R2, jettons |
| Cardano (ADA) | ✅ | ✅ | ✅ | ✅ | ✅ | CIP-1852 |
| Zcash (ZEC) | ✅ | ✅ | ✅ | ✅ | ✅ | **transparent `t1…` only** — not shielded |
| XRP Ledger (XRP) | ✅ | ✅ | ✅ | ✅ | ✅ | destination tag for exchange deposits |
| Stellar (XLM) | ✅ | ✅ | ✅ | ✅ | ✅ | memo for exchange deposits |
| Cosmos Hub (ATOM) | ✅ | ✅ | ✅ | ✅ | ✅ | memo; staked ATOM not counted in the balance |
| NEAR Protocol (NEAR) | ✅ | ✅ | ✅ | ✅ | ✅ | implicit account, to any `.near` name |
| Polkadot (DOT) | ✅ | ✅ | ✅ | ✅ | — | same account as Polkadot.js / Nova; no route trades native DOT |
| Nano (XNO) | ✅ | ✅ | ✅ | ✅ | ✅ | no fee — proof of work computed on your device |
| Decred (DCR) | ✅ | ✅ | ✅ | ✅ | ✅ | the BIP44 account of Trust Wallet / Ledger / Exodus; a swap can pay out DCR but not take it |
| Linea (ETH) | ✅ | ✅ | ✅ | ✅ | — | history while you hold ETH there |
| zkSync Era (ETH) | ✅ | ✅ | ✅ | ✅ | — | history while you hold ETH there |

Plus the native coin of the major EVM networks at your `0x` address (BNB, MATIC, AVAX, FTM, CRO, and ETH on
Arbitrum, Optimism and Base) — with history for each while you hold it, except Fantom and Cronos, which no
source serves without an API key — and NFTs listed by name with **no image fetch**. 🟡 = a swap route exists but did
not quote that coin when last checked. Per-chain detail: **[docs/12-coins-and-chains.md](docs/12-coins-and-chains.md)**.

## Download

<img src="docs/assets/logo-noro.png" width="56" align="right" alt="Noro icon"/>

The current build is **4.10.4** of 25 December 2026; older builds are on the
[releases page](https://github.com/Altumptic/Noro/releases). The icon on the right is what you
will see once it is installed.

| | |
|---|---|
| **Windows installer** | [`PhobiaWallet-Setup-4.10.4.exe`](https://github.com/Altumptic/Noro/releases/download/v4.10.4/PhobiaWallet-Setup-4.10.4.exe) |
| **Windows portable** | [`PhobiaWallet-4.10.4-win-x64-portable.exe`](https://github.com/Altumptic/Noro/releases/download/v4.10.4/PhobiaWallet-4.10.4-win-x64-portable.exe) — one file, no install |
| **Linux** | [`PhobiaWallet-4.10.4-linux-x64.tar.gz`](https://github.com/Altumptic/Noro/releases/download/v4.10.4/PhobiaWallet-4.10.4-linux-x64.tar.gz) — Tor and Monero included |
| **Android** | [`PhobiaWallet-4.10.4-android.apk`](https://github.com/Altumptic/Noro/releases/download/v4.10.4/PhobiaWallet-4.10.4-android.apk) — Android 7.0+, [how to install](docs/guides/android.md) |
| **Checksums** | [`SHA256SUMS-4.10.4.txt`](https://github.com/Altumptic/Noro/releases/download/v4.10.4/SHA256SUMS-4.10.4.txt) |

From the release after 4.10.4 the files are named `Noro-*`. The same files are also attached as `PhobiaWallet-*`, because copies installed earlier update by that name.

**Check before you run anything:**

```bash
sha256sum -c SHA256SUMS-4.10.4.txt --ignore-missing                      # the file is the one published
gh attestation verify PhobiaWallet-Setup-4.10.4.exe --repo Altumptic/Noro   # and it was built here
```

The checksum list is signed as well (`SHA256SUMS-4.10.4.txt.sig`, key in [keys/](keys/README.md)),
and the wallet's own updater refuses a release whose list does not verify.

Every file goes through the same chain before it reaches you, and every link of it can be checked
without trusting this page:

```mermaid
flowchart LR
    A["Tagged commit<br/>on main"] --> B["CI gates<br/>tests · CodeQL · Semgrep<br/>device checks"]
    B --> C["Built on GitHub runners<br/>Windows · Linux · Android"]
    C --> D["Signed<br/>Authenticode · APK key"]
    D --> E["SHA256SUMS<br/>self-checked · signed"]
    E --> F["Attested<br/>Sigstore provenance · SBOM"]
    F --> G["Release page"]
    G --> H(["You verify:<br/>checksum · signature<br/>attestation · rebuild"])
    classDef you fill:#1F3B2C,stroke:#7DCF8F,color:#fff
    class H you
```

Windows files and the APK are also signed by the author (Windows thumbprint
`89C2D871C195D57C14D1911B6C47629DE052C553`, self-signed for now; APK certificate in
[SECURITY.md](SECURITY.md#verifying-what-you-run)). All the checks, and rebuilding it yourself:
**[docs/BUILD_VERIFY.md](docs/BUILD_VERIFY.md)**.

## Quick start

### Use it

1. **Create** a wallet, or **import** any BIP39 phrase (12–24 words) — the addresses match the original wallet.
2. Write the 24 words on **paper**; the wallet then asks for three of them, to catch a mistake while it costs nothing.
3. Turn **Tor** on in Settings *before* you unlock, so no address is ever queried over clearnet.
4. Send a **small test amount** to any new address first. A blockchain transfer is final.

More in **[docs/getting-started.md](docs/getting-started.md)** and the **[user guides](docs/guides/README.md)**
(also [in Ukrainian](docs/guides/user-guide-uk.md)).

### Build from source

You need the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) (pinned in [`global.json`](global.json)). Nothing else.

```bash
git clone https://github.com/Altumptic/Noro.git
cd Noro
dotnet build desktop/Umbrella.Wallet.sln -c Release                                 # build
dotnet run --project desktop/src/Umbrella.Wallet.App                                # run
dotnet test desktop/Umbrella.Wallet.sln -c Release --filter "Category!=Live"        # ~2,000 offline tests
```

Installers, the portable exe, the Linux tarball and the Android APK: **[docs/building.md](docs/building.md)**.

## Architecture

```mermaid
flowchart LR
    subgraph Device["Your device"]
        direction TB
        UI["App — Avalonia UI<br/>desktop and phone layouts"]
        subgraph Core["Core — pure, offline, testable"]
            K["Keys and derivation<br/>BIP39 · BIP32 · SLIP-10 · sr25519"]
            P["Spend planning · fees<br/>Privacy Radar · address safety"]
            S["Transaction builders and signers<br/>one per chain format"]
        end
        subgraph Infra["Infrastructure — the only I/O"]
            V[("Encrypted vault<br/>Argon2id → AES-256-GCM")]
            H["PublicHttp<br/>one client, kill-switch"]
            T["Bundled Tor<br/>a circuit per purpose"]
            X["monero-wallet-rpc<br/>loopback, random login"]
        end
    end
    subgraph Net["Public networks"]
        E["Block explorers and RPC nodes"]
        R["Prices · swap routes · updates"]
        M["Monero node"]
    end
    UI --> Core
    UI --> Infra
    V -- "decrypted in memory only" --> K
    K --> S
    P --> S
    H --> T
    T --> E
    T --> R
    H -. "direct only when Tor-only is off" .-> E
    X -- "through Tor when on" --> M

    classDef secret fill:#2E1013,stroke:#EE3244,color:#fff
    class V,K,S secret
```

**The rule the layout enforces:** `Core` never touches the network, so every piece of money logic —
derivation, coin selection, fee maths, amount parsing, transaction formats, privacy analysis — is tested
offline against published vectors and real mainnet transactions. Everything that talks to the outside
world lives in `Infrastructure` and goes through one Tor-aware client. Layers, data flow and the send path:
**[docs/architecture.md](docs/architecture.md)**.

## Security and privacy

Sending is where a wallet loses people's money, so every chain's send takes the same guarded path:

```mermaid
flowchart LR
    A["Destination<br/>and amount"] --> B{"Valid for this network?<br/>A look-alike of one<br/>in your history?"}
    B -- "no" --> X["Stopped, with the reason"]
    B -- "yes" --> C["Coins and fee read<br/>over Tor"]
    C --> D["Review: fee, balance<br/>before and after,<br/>Privacy Radar"]
    D --> E["Your password"]
    E --> F["Signed on this device<br/>every signature verified"]
    F --> G["Broadcast on a<br/>separate Tor circuit"]
    G --> H{"Clear answer?"}
    H -- "yes" --> I(["Sent / refused"])
    H -- "no" --> J["Settled by transaction id —<br/>never a blind retry"]
    classDef stop fill:#2E1013,stroke:#EE3244,color:#fff
    class X stop
```

The step by step, with what each one prevents: [docs/architecture.md](docs/architecture.md#the-send-path).

| Never leaves your device | Leaves it (behind Tor when Tor is on) |
|---|---|
| Your seed phrase and every private key | The addresses you look up |
| Your vault password | Transactions you broadcast |
| Your private transaction notes | Coin prices you fetch (one fixed list for everyone) |

- **[SECURITY.md](SECURITY.md)** — how to report a vulnerability (privately, [via an advisory](https://github.com/Altumptic/Noro/security/advisories/new)), what is in scope, how we respond.
- **[THREAT_MODEL.md](THREAT_MODEL.md)** — what is defended, and where the defence ends.
- **[PRIVACY.md](PRIVACY.md)** — every server the wallet contacts and what it learns.
- **[docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md)** — the code read from an attacker's side: secrets in logs, memory, files at rest, local services.

### Security baseline

Noro is held to **Strata**, the **Altumptic Product Security Baseline**, as a class A (custody) product. Every
point is checked against the code with its proof, and what falls short is listed with an end date:
**[docs/PSB.md](docs/PSB.md)**.

`PSB-A` · `SIGNED` · `ATTESTED` · `SBOM` · `NO-TELEMETRY` · `TOR-CAPABLE` · `FAIL-CLOSED` · `LOCAL-FIRST` · `AUDIT:NONE` · `DISCLOSURE:OK`

No external audit has been done yet ([AUDIT_STATUS.md](AUDIT_STATUS.md)); the baseline is the
maintainer's own assessment. Please don't open a public issue for anything that could put funds at risk.

## Quality

- **2,000+ offline tests** on every push: derivation and signing pinned to official vectors and to
  transactions the networks accepted, amount parsing, spend planning, privacy on the wire (a SOCKS5 server
  reads each request's circuit, a listener proves the kill-switch opens no socket), and every screen
  rendered headless on desktop and phone.
- **Device checks** on every pull request: the APK on an Android emulator with its Tor bootstrapping, and
  the Linux build on a virtual display reaching check.torproject.org through its own Tor.
- **Static analysis and supply chain:** CodeQL, Semgrep, Dependabot, dependency review, gitleaks, secret
  scanning, OpenSSF Scorecard; Tor and Monero pinned to their projects' signed hashes; a reproducible-build check.
- **Coverage** published weekly. How it all fits together: **[docs/testing.md](docs/testing.md)**.

### Results

Each row says when it was measured. Re-run them yourself with the commands in
[docs/testing.md](docs/testing.md) and [docs/BUILD_VERIFY.md](docs/BUILD_VERIFY.md).

| Check | Result |
|---|---|
| Offline test suite (10 Dec, 4.10.0-beta.7) | ✅ **2,264 / 2,264** passed before release |
| Live tests against real explorers, nodes and GitHub (10 Dec) | 🟡 **66 / 69**: THORChain had paused trading, the public Nano server answered with errors, and the Cosmos archive node no longer searches old transactions |
| The published Beta 6 re-checked as a stranger would (29 Oct) | ✅ every file against its checksum list, and the build attestation of all 11 files and both lists (`scripts/verify-published-release.sh`) |
| Line coverage of the offline suite (9–14 Oct) | **Core 90.6 %** — the money logic: derivation, signing, fees, parsing · Infrastructure 41.9 % (network code; the live tests cover it instead) · App 54.1 % · **58.5 %** overall ([by assembly](docs/testing.md#coverage)) |
| Static analysis (29 Oct) | ✅ CodeQL: **0** open alerts · ✅ Semgrep: **0** open findings, over the C# code, the workflows and secrets |
| Android emulator: app starts, bundled Tor bootstraps (every pull request) | ✅ passed |
| Linux desktop: the build reaches check.torproject.org through its own Tor (every pull request) | ✅ passed |
| Windows signatures of the published Beta 6 (29 Oct) | ✅ thumbprint `89C2…C553`, timestamped, and accepted by the wallet's own update check |
| Decred send: a wrong-key payment from a real coin (9–14 Oct) | ✅ refused by mainnet **only** at the signature |
| Dependabot alerts (19 Dec) | ✅ **0** open |
| OpenSSF Scorecard (26 Oct) | **7.2 / 10**. Its four open findings need a second reviewer, fuzzing, the OpenSSF best-practices badge and required approvals on `main`: things a one-maintainer project does not have yet ([live score](https://scorecard.dev/viewer/?uri=github.com/Altumptic/Noro)) |
| External security audit | ❌ none yet — [AUDIT_STATUS.md](AUDIT_STATUS.md) |

## Roadmap

| | |
|---|---|
| ✅ Shipped | 18 chains with send and history · Tor + kill-switch · Monero full wallet · swaps · staking · Security Center · Privacy Radar · PSBT and PayJoin · duress password · signed, attested releases with SBOM |
| 🆕 New in 4.10 | Key file as a second factor · sync between your devices · Seedless watch-only wallets · panic password · private broadcast · your own explorer key · updates the wallet refuses unless the project signed them · history and activity encrypted per wallet · Zcash sends work after NU8 · paying a Silent Payments address · price alerts · THORChain swaps followed to the end |
| 🔜 Next | Staking on NEAR, Cardano, Polkadot and TON, and your own Electrum server (both in `main`) · Ledger / Trezor |
| 🧪 Beta | Android, with its own Tor and Monero service |
| 🗓 Planned | Byte-for-byte reproducible installers · a CA-issued Windows certificate · an external security audit |
| ❌ Never | Advertising · telemetry · custody of your funds · venture funding |

The full backlog: **[docs/ROADMAP.md](docs/ROADMAP.md)** · every release: **[CHANGELOG.md](CHANGELOG.md)**.

## Contributing

Noro is MIT-licensed and welcomes contributions — start with an issue labelled
[**good first issue**](https://github.com/Altumptic/Noro/issues?q=is%3Aissue+is%3Aopen+label%3A%22good+first+issue%22)
or [**help wanted**](https://github.com/Altumptic/Noro/issues?q=is%3Aissue+is%3Aopen+label%3A%22help+wanted%22).

- **[CONTRIBUTING.md](CONTRIBUTING.md)** — setup, tests, what a good pull request looks like.
- **[Add a coin](docs/adding-a-chain.md)** · **[a language](docs/localization.md)** · **[a theme](docs/theming.md)** · **[fork it](docs/forking.md)**.

Anything that touches the send path, the vault or key derivation needs tests — those are the paths where a
bug costs somebody their money.

## Documentation

| Use the wallet | Trust the wallet | Work on the wallet |
|---|---|---|
| [Getting started](docs/getting-started.md) | [Security policy](SECURITY.md) | [Architecture](docs/architecture.md) |
| [User guides](docs/guides/README.md) · [Українською](docs/guides/user-guide-uk.md) | [Threat model](THREAT_MODEL.md) | [Building](docs/building.md) |
| [Android](docs/guides/android.md) | [Privacy](PRIVACY.md) | [Testing and QA](docs/testing.md) |
| [Feature tour](docs/FEATURES.md) | [Verify a release](docs/BUILD_VERIFY.md) | [Adding a chain](docs/adding-a-chain.md) |
| [Coins and chains](docs/12-coins-and-chains.md) | [Security self-review](docs/SECURITY_REVIEW.md) | [Roadmap](docs/ROADMAP.md) |
| | [Security baseline (PSB)](docs/PSB.md) · [Release keys](keys/README.md) | [Release checklist](docs/RELEASE_CHECKLIST.md) |
| [Troubleshooting](docs/troubleshooting.md) | [The rules (MANIFESTO)](MANIFESTO.md) | [All documentation](docs/INDEX.md) |

## The honest part

- A blockchain transfer is **final** — nobody can reverse it, not us, not a support desk.
- Lose the 24 words **and** the vault password and the funds are gone. That is what self-custody means.
- Tor hides your IP from explorers; it does not make a transparent chain private. Privacy Radar exists to
  show you what yours reveals.
- Zcash here is transparent addresses only, and is listed that way.
- Settings and the list of wallets are stored unencrypted (readable only by your account), because they
  are needed before anything is unlocked. The phrase, notes, contacts, keys, history, activity and
  balances are encrypted, each wallet's with its own key.
- Windows shows "unknown publisher": the certificate is the project's own, not one a company vouches for.
- No external security audit yet. Tests, public CI and this repository are evidence, not a substitute.

## License

**MIT** for the code — [LICENSE](LICENSE). The names and logos stay under [TRADEMARK_POLICY.md](TRADEMARK_POLICY.md)
([forking guide](docs/forking.md)). Third-party components: [THIRD_PARTY_NOTICES.md](THIRD_PARTY_NOTICES.md).
Conduct: [CODE_OF_CONDUCT.md](CODE_OF_CONDUCT.md).

---

<div align="center">

### Altumptic

<sub>An independent cybersecurity brand. No investors, no board to answer to —<br/>
which is exactly why there is no tracking and no cut of your transfers.</sub>

<br/>

<a href="https://t.me/NoroStat">
  <img src="docs/assets/logo-telegram-channel.png" width="64" alt="Noro on Telegram"/>
</a>

**[t.me/NoroStat](https://t.me/NoroStat)** ·
[GitHub](https://github.com/Altumptic/Noro) ·
[altumptic.com](https://altumptic.com)

<sub>Nobody there will ever ask you for your seed phrase.</sub>

[💖 Sponsor this work](https://github.com/sponsors/thefear078) ·
[Terms](TERMS_OF_SERVICE.md) ·
[Privacy Policy](PRIVACY_POLICY.md) ·
[Contact](CONTACT.md)

<sub>© 2026 Altumptic</sub>

</div>
