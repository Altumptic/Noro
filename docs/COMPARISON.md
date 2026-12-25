# Noro compared with other self-custody wallets

**Status date:** 2026-12-23 · **Noro version compared:** 4.10.0 · **Review:** every minor release

This page compares Noro with six wallets people choose for the same job. It has two parts: one measured
on a machine, and one read from each project's own pages. Every cell says where it comes from. A dash
means we did not find the answer in the sources we read, not that the wallet lacks the feature.

Nothing here is an audit, of Noro or of anyone else ([AUDIT_STATUS.md](../AUDIT_STATUS.md)).

---

## 1. Measured: what one password guess costs an attacker

If someone copies the encrypted wallet file, they try passwords offline. The only thing that slows them
is the key derivation the wallet runs on every password. We ran each wallet's own derivation, with the
parameters from its published source, on one machine.

Machine: Intel Xeon @ 2.10 GHz, 4 logical CPUs, Linux, Python 3.13, argon2-cffi 25.1.0; median of 7 runs;
23 December 2026. Reproduce with `python3 scripts/bench-vault-kdf.py 7`.

| Wallet | Derivation (from source) | Memory per guess | Time per guess | Guesses per second |
|---|---|---:|---:|---:|
| **Noro 4.10** | Argon2id, 128 MiB, 3 passes, 2 lanes ([`EncryptedFileSeedVault`](../desktop/src/Umbrella.Wallet.Infrastructure/EncryptedFileSeedVault.cs)) | 128 MiB | 215.7 ms | 4.6 |
| Noro before 4.10 | Argon2id, 64 MiB, 4 passes, 2 lanes | 64 MiB | 137.9 ms | 7.3 |
| Sparrow | Argon2id, 256 MiB, 10 passes, 4 lanes (drongo `Argon2KeyDeriver.SPRW1_PARAMETERS`) | 256 MiB | 688.5 ms | 1.5 |
| MetaMask | PBKDF2-HMAC-SHA256, 900,000 rounds (`@metamask/browser-passworder` default; the extension may pass its own count) | < 1 KiB | 125.8 ms | 7.9 |
| Electrum | PBKDF2-HMAC-SHA512, 1,024 rounds, empty salt (`electrum/storage.py`, `get_eckey_from_password`) | < 1 KiB | 0.4 ms | 2,450.2 |

How to read it:

- **On a CPU**, one guess against Noro costs an attacker about 500 times more than against Electrum, 1.7
  times more than against MetaMask's library default, and about 3 times less than against Sparrow.
- **On a GPU the order changes for PBKDF2.** PBKDF2 needs almost no memory, so a graphics card runs
  thousands of guesses side by side. Argon2id needs its full memory for every guess in flight: a card with
  24 GiB can hold at most 192 Noro guesses at once (24 × 1024 ÷ 128), and 96 Sparrow guesses. That memory
  bound is why Strata 1.1 lists Argon2id, and why it is the right choice; it is arithmetic, not a measured
  GPU figure.
- **Sparrow's setting is still stronger than Noro's.** Noro doubled its memory in 4.10 and stopped there:
  every unlock tries two slots (one may hold a decoy wallet), and the same file has to open on a phone.
- **A vault created before 4.10 keeps 64 MiB until its owner re-creates it**, by setting or removing a key
  file. It is not upgraded on unlock: the password opens one of the two slots, the file cannot say whether
  the other holds a wallet, and an automatic rewrite could erase it.
- A long password matters more than any of these settings. Each extra random word multiplies the work by
  thousands.

---

## 2. Read from each project's pages

Sources were read on 22–23 December 2026. Noro's column points to the file or test that proves it.

| | **Noro** | Cake Wallet | Feather | Exodus | Trust Wallet | Electrum | Sparrow |
|---|---|---|---|---|---|---|---|
| Coins | 18 networks plus EVM side-chains ([coin matrix](ROADMAP.md#6-coin-matrix-summary)) | multi-coin, incl. Monero [C1] | Monero only [F1] | multi-coin | multi-coin | Bitcoin only | Bitcoin only |
| Monero as a full wallet | ✅ local `monero-wallet-rpc` | ✅ [C1] | ✅ [F1] | — | — | ❌ | ❌ |
| Tor inside the app | ✅ bundled, every platform ([TOR.md](TOR.md)) | ✅ marked experimental; "not every connection type supports Tor routing yet" [C1] | ✅ [F1] | — | — | via a proxy you run | — |
| Tor-only mode that fails closed for all wallet traffic | ✅ `KillSwitchTests`, `NetworkIsolationTests`, `MoneroRouteChangeTests` | for fiat and swap features only [C1] | — | — | — | — | — |
| Analytics or telemetry | none; a test fails the build if a server is missing from the list (`NetworkCounterpartyTests`, `NoTelemetryTests`) | — | — | — | device identifiers, IP address and in-app usage; third-party analytics where the user permits, can be switched off [T1] | — | — |
| Hardware wallet signing | ❌ planned (P2.1) | — | ✅ Ledger, Trezor [F1] | ✅ Trezor on desktop; Ledger on mobile [E1] | — | — | — |
| Reproducible builds | 🟡 the wallet's own assemblies rebuild byte for byte; installers not yet ([BUILD_VERIFY.md](BUILD_VERIFY.md)) | — | ✅ and bootstrappable [F1] | — | — | — | — |
| Signed release checksums, build provenance, SBOM | ✅ [PSB.md §3](PSB.md) | — | — | — | — | — | — |
| Pays Silent Payments addresses (BIP-352) | ✅ sending only (`SilentPaymentTests`) | — | — | — | — | — | — |
| Duress password and panic password | ✅ `DuressWalletScenarioTests`, `PanicPasswordTests` | — | — | — | — | — | — |
| Shows what a payment reveals before sending | ✅ Privacy Radar (`PrivacyScoreInspectorTests`) | — | — | — | — | — | — |
| Vault key derivation | Argon2id 128 MiB | — | — | — | — | PBKDF2 1,024 [§1] | Argon2id 256 MiB [§1] |
| Platforms | Windows, Linux, Android (beta) | — | desktop | desktop, mobile [E1] | mobile, browser | desktop, Android | desktop |
| External security audit | ❌ none yet ([AUDIT_STATUS.md](../AUDIT_STATUS.md)) | — | — | — | — | — | — |

Sources:
[C1] docs.cakewallet.com, "Built-in Tor".
[F1] docs.featherwallet.org, "Feature comparison" (Feather, Monero CLI, Monero GUI).
[E1] exodus.com/trezor.
[T1] trustwallet.com/privacy-notice.
[§1] the source files named in §1.

Rows without a letter for a competitor are common knowledge we did not re-check for this page; they are
not used in any claim below.

---

## 3. What Noro can say, and what it cannot

These sentences are safe to use in announcements because each one points to a proof above.

- **One wallet for 18 networks, with Monero as a full wallet and Tor in the box.** Among the wallets on this
  page, Cake Wallet is the only other one documented as multi-coin with Monero and built-in Tor, and its
  documentation calls its Tor experimental and partial.
- **Tor-only mode stops every request that cannot go through Tor, including the Monero service.** Cake
  Wallet documents Tor-only for its fiat and swap features.
- **No analytics, and the build fails if the code can reach a server that is not on the published list.**
- **A duress password and a panic password**, and a pre-send report of what the payment reveals on-chain.
- **Signed checksums, build provenance and an SBOM on every release; the code that derives keys and signs
  rebuilds byte for byte.**

Do not say, until it is true:

- "audited" (no external audit yet);
- "hardware wallet support" (planned, P2.1);
- "reproducible builds" without "of the wallet's assemblies" (installers are not yet);
- "stronger encryption than Sparrow" (it is weaker by the measure in §1);
- anything Strata forbids: "military-grade", "unhackable", "100% anonymous".

---

## 4. Where Noro is behind, and what closes it

| Gap | Who has it | Roadmap item | What closes it |
|---|---|---|---|
| Hardware wallet signing | Feather, Exodus | P2.1 | Ledger and Trezor devices to test on; Bitcoin first |
| External security audit | — | R.3 | Send the scope ([AUDIT_SCOPE.md](AUDIT_SCOPE.md)) to two firms; a budget decision |
| Windows publisher shown as unknown | — | R.1 | A certificate from a certificate authority; a cost decision |
| macOS and iOS | Exodus, Sparrow (macOS) | H.6, H.7 | Apple Developer ID (US$99 a year) and a Mac to test on |
| Vault derivation weaker than Sparrow's | Sparrow | N.7 | Raise from 128 to 256 MiB after measuring unlock time on a low-end Android phone |
| Installers not reproducible | Feather | R.4 | Deterministic installer and APK builds |

---

📖 Back to [Documentation Index](INDEX.md)
