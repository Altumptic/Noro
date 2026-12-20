# Audit status

**Last updated:** 2026-12-20

## External security audit

**No independent third-party security audit has been performed yet.**

When one is completed, this file will link:

- auditor name and scope;
- date and commit/tag audited;
- full report (including findings), not only a marketing badge;
- which items were fixed and which remain accepted risk.

Until then, do **not** describe Phobia as “audited” in README, store listings, or press.

## What exists today (not a substitute for an audit)

| Control | Where |
|---|---|
| Offline unit / integration tests (about 2,210) | CI `desktop` job |
| Rendered-screen tests: every desktop and phone section drawn headless with the real styles | `desktop/tests/Umbrella.Wallet.UiTests` |
| Monero service login checked against the real `monero-wallet-rpc` | CI `supply-chain` job |
| Bundled Tor and Monero checked against the projects' signed sums | CI `supply-chain` job |
| Reproducible build check (two paths, byte-identical assemblies) | CI `reproducible-build` job |
| Signed-transaction vectors: every send path, swap and staking encodings | `desktop/tests` |
| CodeQL | `.github/workflows/codeql.yml` |
| gitleaks / Dependabot / vulnerable-package gate | Security workflows |
| Every GitHub Action pinned to a commit SHA; OpenSSF Scorecard weekly | `.github/workflows/*.yml`, `scorecard.yml` |
| Signed releases (Authenticode, stable APK key), build attestations, SBOM, immutable tags | [docs/BUILD_VERIFY.md](docs/BUILD_VERIFY.md) |
| Public threat model & privacy docs | [THREAT_MODEL.md](THREAT_MODEL.md), [PRIVACY.md](PRIVACY.md) |
| Self-assessment against the Altumptic Product Security Baseline | [docs/PSB.md](docs/PSB.md) |
| Coordinated vulnerability disclosure | [SECURITY.md](SECURITY.md) |

## Reports from outside

A report from a researcher is not an audit: it covers what the researcher looked at, and nothing else.

| Date | From | Scope | Result |
|---|---|---|---|
| 2026-12-20 | Mohamad Pahrulroji | The beta update path, on 4.10.0-beta.8 | One Medium, confirmed (PHB-2026-13): an older signed beta could be offered as a newer one. Already closed in 4.10.0-beta.9; regression test added — [SECURITY/VULNERABILITY_HISTORY.md](SECURITY/VULNERABILITY_HISTORY.md) |

## Internal reviews

| Date | Scope | Result |
|---|---|---|
| 2026-10-07 | Beta readiness: network privacy checked on the wire (SOCKS handshakes, DNS), the local Monero service, Android kill-switch, prices and currency, release pipeline | Seven issues, one High — all fixed, listed in [SECURITY/VULNERABILITY_HISTORY.md](SECURITY/VULNERABILITY_HISTORY.md) |
| 2026-12-02 | Review threads on #169 and the unlock path, measured with the headless harness | One High (records from Beta 6 could go to the duress decoy when it was opened first after updating: they are now deleted unread), two Medium (watched UTXO addresses had no history; restore could read an older watch list), and an unlock that could freeze for good on #169 (a blocking read on the UI thread). All fixed on #169 before release, each with a test |
| 2026-10-29/30 | Altumptic baseline: cryptography, the update path, links, transport, layer isolation, records at rest | One High (PHB-2026-11, the duress decoy listed the real wallet's history) and one Medium (PHB-2026-10, updates trusted on same-page hashes), plus five hardening changes, fixed for the next Beta; four time-limited exceptions — [docs/PSB.md](docs/PSB.md), [docs/SECURITY_REVIEW.md §7](docs/SECURITY_REVIEW.md#7-against-the-altumptic-baseline-2026-10-29) |

An internal review is the author checking their own work. It finds real bugs (the table above is the
proof) but it is not independent, and it is not called an audit anywhere.

## Planned

The scope to send to reviewers is [docs/AUDIT_SCOPE.md](docs/AUDIT_SCOPE.md): what is reviewed in which order, what the reviewer is given, and what is published afterwards. Roadmap items: **R.3** (external security review) and **R.1** (a Windows code-signing certificate from a certificate authority).

## Contact

Security reports: [GitHub Security Advisories](https://github.com/Altumptic/Phobia-Wallet/security/advisories/new)  
Author: [CONTACT.md](CONTACT.md)

---

📖 Back to [Documentation Index](docs/INDEX.md)

