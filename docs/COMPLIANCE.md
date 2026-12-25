# Controls and standards map

**Status date:** 2026-12-23 · **Owner:** the maintainer · **Review:** every release  
**Related:** [PSB.md](PSB.md) · [THREAT_MODEL.md](../THREAT_MODEL.md) · [AUDIT_SCOPE.md](AUDIT_SCOPE.md) ·
[ROADMAP.md](ROADMAP.md)

> **This is a self-assessment, not a certification.** Noro holds no ISO, GDPR, CRA, MiCA, DORA, OWASP or
> WCAG certificate, and has had no external security audit. A framework named below means "these are the
> controls we compare ourselves with", nothing more.

How to read the status column:

| Status | Meaning |
|---|---|
| **Tested** | In the code, and an automated test fails if it breaks. The test is named. |
| **Implemented** | In the code or the process, with no automated test that guards it. |
| **Partial** | Some of it exists. The row says what does not. |
| **Gap** | Not there. |

Test names are classes in `desktop/tests/Umbrella.Wallet.Core.Tests` (add `Tests` to the name).

---

## 1. Risk and control matrix (STRIDE)

| # | Threat | STRIDE | Controls | Proof | Status | What remains |
|---|---|---|---|---|---|---|
| R1 | A stolen disk or vault file is brute-forced offline | Information disclosure | Argon2id (128 MiB, 3 passes, 2 lanes; vaults created before 4.10: 64 MiB, 4 passes), AES-256-GCM, fixed-size vault file; optional key file mixed into the key derivation | `EncryptedFileSeedVault`, `DeniableVaultFormat`, `KeyFile` | Tested | A weak password stays weak unless the key file is on. No hardware-bound key (see R3) |
| R2 | Someone with the unlocked or locked device | Spoofing | Auto-lock on desktop and Android (5 minutes by default), unlock throttle, panic password; on Android the open wallet is kept out of screenshots and recent apps | `UnlockThrottle`, `PanicPassword`, `AppBackgroundLock` | Tested | No biometric unlock. The screen protection has no automated test |
| R3 | A copied data folder is opened on another machine | Information disclosure | Everything secret is encrypted under the password or the seed | `WalletDataSealing`, `SealedFile` | Partial | Wallet names and private settings are sealed with DPAPI (Windows) an Android Keystore key, or on Linux a key in the desktop's keyring if there is one (`LocalSeal`, `KeyringTests`). The vault file itself is not wrapped by the system key (PSB E-1) |
| R4 | Coercion: made to open the wallet | Information disclosure | Duress decoy in the same file; records kept per secret | `DuressWalletScenario`, `DuressRecords` | Tested | Two snapshots of the file over time can show a second wallet was added |
| R5 | Memory scraping by malware running as the user | Information disclosure | Key and plaintext buffers zeroed where the code owns them | `SensitiveBytes` | Partial | .NET strings holding the phrase cannot be wiped. Malware running as you is out of scope in the threat model |
| R6 | A tampered release or update | Tampering | Signed checksum list the updater requires, pinned code-signing certificate, pinned APK key, attestations, SBOM | `ReleaseSignature`, `WindowsSignature`, `UpdateService`, `RepositoryHome` | Tested | The certificate is self-signed. Installers are not byte-reproducible |
| R7 | A poisoned dependency or bundled program | Tampering | NuGet and Cargo lock files, Actions pinned by commit, Tor and Monero checked against signed sums, CodeQL, Semgrep, gitleaks | CI jobs `supply-chain`, `dependency-review`, `dotnet-vulnerable` | Tested | One maintainer; no second reviewer |
| R8 | A malicious or wrong RPC or explorer | Tampering, spoofing | A failed read is shown as unread, never as zero; the user can set their own servers; values signed are checked against what was reviewed | `BalanceReadout`, `ChainEndpoint`, `SendSafetyIntegration` | Tested | Public servers can still withhold history |
| R9 | A network observer or man in the middle | Information disclosure | HTTPS only with TLS 1.2 or later, bundled Tor, kill-switch, circuit isolation per purpose | `NetworkIsolation`, `KillSwitch`, `TorStreamIsolation` | Tested | Tor does not hide what a transparent chain publishes |
| R10 | Address poisoning and look-alike destinations | Spoofing | The destination is compared with known ones and a look-alike is flagged; checksum validation per chain; spam tokens marked | `AddressSafety`, `DestinationAddressCheck`, `SpamTokenInspector` | Tested | A user can still confirm past a warning |
| R11 | Phishing builds pretending to be Noro | Spoofing | One official source, verification guide, in-app self-check | [BUILD_VERIFY.md](BUILD_VERIFY.md), [VERIFY_YOUR_WALLET.md](VERIFY_YOUR_WALLET.md) | Implemented | No store listing or certificate-authority identity |
| R12 | Hostile input crashes a parser | Denial of service | Deterministic fuzzing of every address decoder, PSBT, payment links, watch-only lines, server transactions, TON cells and Polkadot metadata | `ParserFuzz`, `OutsideDataFuzz` | Partial | No coverage-guided fuzzing |
| R13 | The app leaks who you are | Information disclosure | No analytics, crash reporting or accounts; every server the app contacts is listed in the app | `NoTelemetry`, `NetworkCounterparty` | Tested | See GDPR note on prices below |
| R14 | A payment is denied or disputed later | Repudiation | The chain is the record; local history and a receipt with the transaction id | `HistoryStore`, `SendSheet` | Implemented | The wallet cannot reverse a payment |

Nothing in a self-custody desktop app maps to *elevation of privilege* beyond R5 to R7: there is no server and
no account with roles.

---

## 2. European rules

| Rule | What it asks that applies here | Where we stand |
|---|---|---|
| **GDPR** | Data minimisation, security of processing, access and erasure | No personal data leaves for the project: it runs no server. Data stays on the device, encrypted; one command wipes it (`DataWiper`) and a backup exports it. **Partial:** price, balance and update requests go to third-party servers by default (the update check can be turned off), and there is no per-service consent step before the first price request |
| **Cyber Resilience Act** | Secure by default, SBOM, vulnerability handling, signed updates, a support period | SBOM (SPDX) on each release, [SECURITY.md](../SECURITY.md) with private reporting, [vulnerability history](../SECURITY/VULNERABILITY_HISTORY.md), signed updates. Support for each line is stated in [SECURITY.md](../SECURITY.md#supported-versions); a security mailbox with a PGP key; a written [reporting procedure](../SECURITY/COORDINATED_DISCLOSURE.md#reporting-to-the-authorities-cyber-resilience-act) for actively exploited vulnerabilities. **Gaps:** no fixed support period with an end date (to be set before 11 December 2027), no conformity assessment or CE marking, the reporting procedure has never been exercised |
| **MiCA** | Applies to crypto-asset service providers | The wallet is self-custody: the project never holds keys or funds ([TERMS_OF_SERVICE.md](../TERMS_OF_SERVICE.md)). Swaps are made by third parties the user chooses. This is the project's reading, **not legal advice** |
| **DORA** | Applies to financial entities and their ICT providers | The project is neither. Offline signing (PSBT) and fallback servers exist for the user's own resilience (`Psbt`, `EndpointFailover`) |
| **Transfer of Funds Regulation (EU) 2023/1113** ("travel rule") | Applies to crypto-asset service providers, including for transfers to and from self-hosted addresses | The obligations fall on the provider on the other side of a transfer, not on self-hosted wallet software. A user sending to an exchange may be asked by that exchange to prove the address is theirs; the wallet's Sign & verify message screen proves control of its Ethereum address (EIP-191); for other coins the usual proof an exchange accepts is a small test transfer. Project's reading, **not legal advice** |
| **European Accessibility Act** (Directive (EU) 2019/882) | Accessibility of listed products and services, from 28 June 2025 | Not claimed to apply: Noro is free software with no paid service, and the project is a microenterprise. The WCAG row below is followed anyway. Project's reading, **not legal advice** |

## 2a. Ukraine

| Law | What it asks that applies here | Where we stand |
|---|---|---|
| **Law No. 2297-VI "On Personal Data Protection"** | Lawful, minimal processing of personal data, the data subject's rights | The project processes no personal data of users: no account, no server, no analytics. Data on the device stays under the user's control and can be erased with `DataWiper`. Third-party servers the wallet contacts are listed with what each learns ([PRIVACY.md](../PRIVACY.md)) |
| **Law No. 2074-IX "On Virtual Assets"** | Licensing and supervision of virtual-asset service providers | **Not in force** on the status date: its entry into force is tied to Tax Code amendments that have not been adopted (bill 10225-д passed its first reading on 3 September 2025 and awaits the second). When it applies, it addresses service providers; Noro holds no user's keys or funds. Re-check at every release. Project's reading, **not legal advice** |
| **Law No. 2163-VIII "On the Basic Principles of Cybersecurity of Ukraine"** | Duties for critical infrastructure and state bodies | Does not apply to the project. The controls in §1 and the disclosure process in [SECURITY.md](../SECURITY.md) are kept regardless |

---

## 3. Information security and quality standards

| Standard | Area compared | Covered by | Gaps |
|---|---|---|---|
| ISO/IEC 27001:2022 Annex A | 8.24 cryptography; 8.25–8.29 secure development and testing; 8.8 vulnerabilities; 8.32 change management; 5.23 external services | R1, R6, R7; CI gates; branch rules; [WORKFLOW.md](WORKFLOW.md) | Organisational controls (risk register review, access reviews, incident exercise) do not exist for a one-person project |
| ISO/IEC 27701 | Privacy by design, minimisation, disclosure of third parties | R13; [PRIVACY.md](../PRIVACY.md) | No records-of-processing document |
| ISO/IEC 25010 | Performance efficiency, reliability, usability | `UnlockPerformance`; [PRODUCT-QUALITY.md §4](PRODUCT-QUALITY.md) | Cold start and memory have no measured targets in CI |
| OWASP MASVS (Android) | STORAGE, CRYPTO, AUTH, NETWORK, PLATFORM | Encrypted storage, `allowBackup="false"`, screenshots blocked on secret screens and, by default, whenever the wallet is open (`FLAG_SECURE`), TLS only; names and private settings under an Android Keystore key | **Gaps:** the vault is not bound to the Keystore, no biometric authentication, no tampering checks; the Keystore path has not been exercised on a physical phone |
| OWASP ASVS (desktop, where it applies) | Cryptography, data protection, communications, files | R1, R3, R9; atomic owner-only writes | Not walked requirement by requirement |
| WCAG 2.2 AA | Contrast, keyboard, screen-reader names | Contrast of every theme and accent is tested (`Theming`, `ServerSet`), and of every text on nine screens in every theme (`AccessibilityTests`); Tab reaches every control there; keyboard shortcuts and a command palette; every button, switch and field has a name (`AccessibleName`); interface size up to 125%; animations can be switched off | **Partial:** no test with a real screen reader and no manual audit, so no conformance claim |

---

## 4. Next controls, in order

| Order | Control | Closes |
|---|---|---|
| 1 | Wrap the vault key with the OS keystore (DPAPI, Secret Service, Android Keystore), opt-in, with the password still sufficient on its own | R3, MASVS-STORAGE |
| 2 | A consent step for third-party services on first run, each with an off switch | GDPR row |
| 3 | A support period with an end date | CRA row |
| 4 | Coverage-guided fuzzing of the same parsers | R12 |
| 5 | A screen-reader pass on Windows (Narrator) and Android (TalkBack) | WCAG row |
| 6 | Biometric unlock on Android | R2, MASVS-AUTH |

Each of these changes how existing wallets are opened or what the first run shows, so each is its own change
with its own tests.

---

📖 Back to [Documentation Index](INDEX.md)
