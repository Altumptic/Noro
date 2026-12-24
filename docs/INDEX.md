# Noro documentation

This is the **central index** for all official Noro documents.

Noro is a non-custodial crypto wallet (.NET 8 + Avalonia) for **Windows and Linux**, with an
**Android** app in beta. There is no web app and no backend that knows who you are.

---

## Which document should I read?

| If you want to… | Start here |
|---|---|
| See everything the wallet does | [Feature tour](FEATURES.md), with screenshots |
| Install and use the wallet | [Getting started](getting-started.md) · [User guides](guides/README.md) · [On Android](guides/android.md) |
| Read everything in Ukrainian | [Посібник користувача](guides/user-guide-uk.md) |
| Follow day-to-day engineering workflow | [WORKFLOW.md](WORKFLOW.md) |
| Understand the philosophy | [MANIFESTO.md](../MANIFESTO.md) |
| Know what is defended (and what is not) | [THREAT_MODEL.md](../THREAT_MODEL.md) |
| See what data leaves the device | [PRIVACY.md](../PRIVACY.md) |
| Report a vulnerability | [SECURITY.md](../SECURITY.md) |
| See how the wallet meets the Altumptic security baseline | [PSB.md](PSB.md) |
| Check that a download is genuine | [BUILD_VERIFY.md](BUILD_VERIFY.md) · [release keys](../keys/README.md) |
| Build from source | [building.md](building.md) |
| Add a new coin | [adding-a-chain.md](adding-a-chain.md) |
| See what is left to build | [ROADMAP.md](ROADMAP.md) |
| Contact / support | [CONTACT.md](../CONTACT.md) · [SUPPORT](../.github/SUPPORT.md) |

---

## For users

| Document | Description |
|---|---|
| [Feature tour](FEATURES.md) | Every part of the wallet, with screenshots, and what it costs |
| [Getting started](getting-started.md) | Download, verify, first wallet, Tor, first send |
| [Android](guides/android.md) | The phone app: installing the APK, the layout, what it does not do yet |
| [Swap](guides/swap.md) | Any coin for any coin: routes, review, paying, following a swap |
| [Staking](guides/staking.md) | Stake TRX, SOL, ATOM, NEAR, ADA, DOT and TON from the wallet; claim, unstake, withdraw |
| [Your own server](guides/own-server.md) | Read Bitcoin and Litecoin from your own Electrum or Esplora server |
| [Connect](guides/connect.md) | Watched addresses and read-only exchange keys |
| [Wallets and settings](guides/wallets-and-settings.md) | Several wallets, restore a removed one, Settings search, interface |
| [Посібник українською](guides/user-guide-uk.md) | The whole wallet, step by step, in Ukrainian |
| [Troubleshooting](troubleshooting.md) | Slow balances, Monero sync, failed sends, spam tokens |
| [SECURITY.md](../SECURITY.md) | Verify downloads, report vulnerabilities |
| [PRIVACY.md](../PRIVACY.md) | What leaves your device, when, and why |
| [PRIVACY_POLICY.md](../PRIVACY_POLICY.md) | Formal privacy policy (store / public) |
| [TERMS_OF_SERVICE.md](../TERMS_OF_SERVICE.md) | Terms of use |
| [CHANGELOG.md](../CHANGELOG.md) | What changed in each release |

## For developers

| Document | Description |
|---|---|
| [architecture.md](architecture.md) | Layers, data flow, the send path, repository layout |
| [building.md](building.md) | Compile, test, package installers |
| [WORKFLOW.md](WORKFLOW.md) | How to add coins and keep ROADMAP honest |
| [HARDWARE_WALLETS.md](HARDWARE_WALLETS.md) | Malware residual risk + PSBT / hardware path |
| [LICENSE_CHANGE.md](../LICENSE_CHANGE.md) | MIT switch announcement |
| [testing.md](testing.md) | Test layers, how to run them, coverage, what the suite protects, honest gaps |
| [adding-a-chain.md](adding-a-chain.md) | Full procedure for a new cryptocurrency |
| [12-coins-and-chains.md](12-coins-and-chains.md) | Capability matrix for every chain |
| [localization.md](localization.md) | Languages and parity tests |
| [theming.md](theming.md) | Themes and contrast rules |
| [forking.md](forking.md) | Licence limits and rebrand checklist |
| [CONTRIBUTING.md](../CONTRIBUTING.md) | How to contribute |
| [ROADMAP.md](ROADMAP.md) | Single backlog (English) |

## For security researchers

| Document | Description |
|---|---|
| [PSB.md](PSB.md) | Altumptic Product Security Baseline, class A: each requirement with its proof, and the dated exceptions |
| [COMPLIANCE.md](COMPLIANCE.md) | Threats, controls and their tests, mapped to GDPR, CRA, ISO 27001, OWASP MASVS, WCAG and Ukrainian law, with the gaps |
| [COMPARISON.md](COMPARISON.md) | Noro next to six other wallets: a measured password-guess cost and a sourced feature table |
| [adr/0001-rust-core.md](adr/0001-rust-core.md) | Why a Rust core, what was measured, and the order of the migration |
| [AUDIT_SCOPE.md](AUDIT_SCOPE.md) | What an external security review covers, in which order, and what is published afterwards |
| [PRODUCT-QUALITY.md](PRODUCT-QUALITY.md) | What people notice, what makes the wallet worth choosing, the quality bar and the 30/60/90-day plan |
| [STANDARDS.md](STANDARDS.md) | How every document is written, labelled, dated and kept current |
| [THREAT_MODEL.md](../THREAT_MODEL.md) | Attack vectors, residual risk |
| [COLD_SIGNING_THREAT_MODEL.md](COLD_SIGNING_THREAT_MODEL.md) | Signing with a phone (P2.6): attacks, requirements and tests, written before the code |
| [security-model.md](security-model.md) | Crypto choices and explicit non-goals |
| [SECURITY_REVIEW.md](SECURITY_REVIEW.md) | Self-review: secrets in logs, memory wiping, file permissions, local services |
| [SECURITY.md](../SECURITY.md) | Private reporting process |
| [AUDIT_STATUS.md](../AUDIT_STATUS.md) | External audit: none yet |
| [BUILD_VERIFY.md](BUILD_VERIFY.md) | Verify a release: checksums, signatures, attestation, rebuilding |
| [keys/](../keys/README.md) | The public release keys and certificate the wallet pins |
| [RELEASE_CHECKLIST.md](RELEASE_CHECKLIST.md) | What must hold before a release is announced, and the release-notes template |
| [security.txt](../.well-known/security.txt) | Machine-readable security contact (RFC 9116) |
| [CODE_SIGNING.md](CODE_SIGNING.md) | Windows code signing: the routes to a trusted certificate, and what the pipeline needs then |
| [VERIFY_YOUR_WALLET.md](VERIFY_YOUR_WALLET.md) | Self-verify outline (P1.20) |
| [TOR.md](TOR.md) | Bundled Tor, kill-switch, circuits |
| [REPO_HARDENING.md](REPO_HARDENING.md) | GitHub security + legal checklist (live status) |
| [PRE_BETA_CHECKLIST.md](PRE_BETA_CHECKLIST.md) | What is done vs what blocks a public beta |
| [WORKFLOW.md](WORKFLOW.md) | Coin-add + docs update process (phases 1–4) |
| [SECURITY/](../SECURITY/README.md) | Coordinated disclosure + vulnerability history |
| [LEGAL/](../LEGAL/README.md) | Legal map + App Store privacy pointer |


## Philosophy & legal (repository root)

| Document | Purpose |
|---|---|
| [MANIFESTO.md](../MANIFESTO.md) | The rules the code is held to |
| [LICENSE](../LICENSE) | MIT (since 2026-09-22 — see [LICENSE_CHANGE.md](../LICENSE_CHANGE.md)) |
| [LICENSE_SUMMARY.md](../LEGAL/LICENSE_SUMMARY.md) | Plain-English license map |
| [TRADEMARK_POLICY.md](../TRADEMARK_POLICY.md) | Name and logo protection |
| [CODE_OF_CONDUCT.md](../CODE_OF_CONDUCT.md) | Community standards |
| [GEO_BLOCKING.md](../GEO_BLOCKING.md) | Restricted jurisdictions (store policy) |
| [APP_STORE_NOTES.md](../APP_STORE_NOTES.md) | Approved store wording |
| [CONTACT.md](../CONTACT.md) | GitHub, Telegram, email |
| [THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md) | Tor, Monero, and other components |

## Machine-readable map

See [`_index.yml`](_index.yml) for a structured index used by tooling and humans.

## Repository layout (docs-related)

```
Noro/
├── README.md                 ← product overview (start here)
├── MANIFESTO.md              ← core philosophy
├── SECURITY.md · PRIVACY.md · THREAT_MODEL.md
├── TERMS_OF_SERVICE.md · PRIVACY_POLICY.md · TRADEMARK_POLICY.md
├── docs/
│   ├── INDEX.md              ← you are here
│   ├── getting-started.md
│   ├── ROADMAP.md
│   ├── architecture.md · building.md · …
└── .github/SUPPORT.md
```

---

*Last updated: 2026-12-24 · Wallet version [4.10.1](../VERSION)*

📖 This page is the documentation hub. The look of the product: [NORO-DESIGN.md](NORO-DESIGN.md). Product overview: [README.md](../README.md).
