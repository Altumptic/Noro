# Product quality: what people feel, what makes it worth choosing, and the bar to reach

**Status date:** 2026-12-25 · **Owner:** the maintainer · **Review:** monthly, and after every release  
**Related:** [ROADMAP.md](ROADMAP.md) (the backlog and its IDs) · [PSB.md](PSB.md) (the security baseline) · [STANDARDS.md](STANDARDS.md) (how claims are written)

This document says where Noro stands as a product, not only as code. It lists what a person
notices first, what makes the wallet worth choosing over others, and the measurable bar that the next
releases must meet. Every claim here has a proof or is marked as open. Items refer to roadmap IDs.

---

## 1. Where the product stands

### 1.1 Strengths, with proof

| Strength | Proof | Why it matters to a person |
|---|---|---|
| Security claims are checked, not promised | [PSB.md](PSB.md) maps each requirement to a test, a signature or an attestation. Network isolation is a CI job (`NetworkIsolationTests`). | A reader can verify the claim without trusting the project. |
| Transaction formats match reference implementations | Test vectors from Zcash (ZIP-243 and ZIP-244), Stellar, XRP, Polkadot, Nano and Decred. | A payment built by this wallet is accepted by the network, not only by the wallet itself. |
| Features most wallets do not have | Duress and panic passwords, watch-only wallets with PSBT signing, private broadcast for Bitcoin, Privacy Radar, the "what leaked" report after a send. | These answer real questions: who is watching, what a payment reveals, what happens under pressure. |
| Limits are written next to features | Privacy Radar and the send report state what is not protected. First-run statements say the same. | Users are not surprised later, and the text is honest in six languages. |
| Broad test base | 2,563 core and 16 UI offline tests, and 73 live checks against real explorers, nodes and GitHub (2026-12-25, Windows). | Regressions in the send path are caught before release. |
| Supply chain | Build attestations, SBOM, pinned Tor and Monero, immutable release tags, CodeQL and Semgrep with zero open alerts (2026-10-29). | Protects against a tampered download, which is a common attack on wallets. |

### 1.2 What a person notices first, ranked

| Rank | Observation | Roadmap | State on 2026-11-14 |
|---|---|---|---|
| 1 | Unlock is slow, and the window stalls after the password. | N.3 | The freeze is fixed and unlock is about 1.5 s (headless, 2026-12-10). Address derivation, which held the window after the password, runs off the UI thread since 2026-12-23. Release build, headless, i5-12450H with 16 GB (2026-12-25): an unlock took about 0.4 s. |
| 2 | ZEC sends fail on the public build. | N.0 | ✅ Fixed in 4.10.0-beta.7, released 2026-12-10. |
| 3 | No hardware wallet. Serious users ask for it first. | P2.1 (H.2) | Not started. Needs physical devices to test on. |
| 4 | No audit. The wallet says so, which is honest, and it still weighs on trust. | R.3 | `AUDIT:NONE`. The scope for reviewers is written: [AUDIT_SCOPE.md](AUDIT_SCOPE.md). |
| 5 | Balances come from public servers. When a server is silent, the wallet says "could not be read". | §7 of ROADMAP | Honest behaviour. It is also inconvenient, and it is the first thing a user sees on a bad day. |
| 6 | The Windows publisher is shown as unknown. | R.1 | Self-signed certificate. A certificate from a certificate authority is needed. |
| 7 | The documentation is long, and a newcomer cannot find the main point quickly. | this file, ROADMAP §1 | Improved on 2026-11-08. The README should link here for newcomers. |

### 1.3 Blockers before anything else

These block the next merge and the next release. They come first in the plan.

| ID | Blocker | Next step | Proof when done |
|---|---|---|---|
| Q.1 | ✅ Three review findings on #169 (one High). | Done and released in 4.10.0-beta.7. | A test for each finding; merged. |
| Q.2 | ✅ ZEC sends failed on Beta 6. | Done: released 2026-12-10. A live ZEC send with real funds is still not recorded. | The release page lists the new Beta. |
| Q.3 | Unlock is measured (2026-12-02). | Done: `UnlockTimings` records each step in memory; the headless harness times UI stretches; the freeze is fixed. Release build, headless, i5-12450H with 16 GB (2026-12-25): 0.4 s in all, of which 0.3 s is the password check off the UI thread; each screen opens in up to 0.5 s the first time and about 0.1 s or less after. Open: the same with a visible window. | Targets in §4 met on a typical desktop, measured with the window. |

---

## 2. Altumptic standard: gap to close

[PSB.md](PSB.md) is the conformance page. The table below lists what is open against the standard as a
product, not only as code.

| Requirement (PSB section) | State | Action | Roadmap | Due |
|---|---|---|---|---|
| Independent review of cryptography and key handling (PSB §7: a second reviewer for security-sensitive changes; §9: evidence pack) | `AUDIT:NONE` | Scope written 2026-12-02 ([AUDIT_SCOPE.md](AUDIT_SCOPE.md)). Send it to two firms and compare quotes. | R.3 | Sent by 2026-12-31 (not sent on 2026-12-25) |
| Reproducible installers (§3.1, §4.2) | Managed assemblies are byte-identical; installers and the APK are not | Publish which files reproduce, and make the installer reproducible or document why it cannot be. | R.4 | 2027-Q1 |
| Certificate from a certificate authority for Windows (§3.2) | Self-signed | Order a certificate for an individual developer. | R.1 | Order by 2026-12-15 (overdue: no order recorded) |
| Security email and a security.txt on a domain (§8) | ✅ Both public on altumptic.com, with a PGP key | None. | R.7, R.8 | done 2026-12-10 |
| Limits named next to features (§0 P6) | Done for Privacy Radar, the send report and the first run | Check every new feature against this rule before merge (STANDARDS §2). | ongoing | every change |
| Monthly documentation review (ROADMAP M.6) | Done on 2026-12-25 | Repeat monthly; record the date at the top of each document. | M.6 | 2027-01-25 |
| Altumptic site describes Noro accurately | Site (`OUTR/src/content.ts`) calls the wallet "анонімний". The standard forbids this claim without proof. | ✅ The word is gone from the site's source (checked 2026-12-25). | — | done |

---

## 3. What makes people choose it

Ranked by how much they would matter to a careful user, and by how few wallets offer them. A feature is
listed here only if it exists, or if the work is scheduled. Each one needs its claim written under §5.

### 3.1 Verification on every screen (exists partly, make it live)

**What exists:** Privacy Radar and its score in the Security Center; the send report that names the
IP, the kill-switch, the input linkage and the change; the first-run statements.

**What to build:** a line under each action, for example "this payment goes through Tor, the explorer sees
these addresses, the broadcast goes to node X". The information already exists in the send path.

**Why it is unusual:** most wallets say "private" in general. Few say, for this payment, who sees what.

**Status:** the line is on Send, Receive, the send and swap reviews and staking. It names the route, what
servers see, and the refusal when the gate would refuse; it comes from the same state as the gate
(`SendTransportGate`, `RouteLineTests`). The send review also names the server that is handed the payment first (`PaymentServerTests`).

**Roadmap:** item Q.4.

### 3.2 Cold signing with a phone (new)

**What exists:** PSBT export, review and signing (H.1); watch-only wallets (H.5); the Android APK with Tor
and Monero.

**What to build:** a flow where the computer holds no keys. It builds the payment as a PSBT, shows it as a
QR code, the phone reviews and signs it, and the signed result comes back by QR.

**Why it matters:** a computer that is compromised cannot sign. This is the practical answer to "malware
on my PC", and it does not need a hardware wallet.

**Risks:** the phone becomes the place where keys live, so its signing screen must show the amount, the
address and the fee on its own. This is a large job; it needs a threat model of its own before code.

**Threat model:** [COLD_SIGNING_THREAT_MODEL.md](COLD_SIGNING_THREAT_MODEL.md).

**Roadmap:** new item P2.6, after Q.1 to Q.3. **Test:** a PSBT built on the computer is signed on the phone
and finalised on the computer, and a tampered PSBT is refused by the phone.

### 3.3 Recovery drill (partly exists)

**What exists:** the phrase check on paper (P1.8).

**What to build:** a practice run that restores a test wallet from the phrase alone, on a machine with no
network, and shows the result in plain words.

**Why it matters:** most people never test their backup. A drill makes the backup real.

**Status:** done after 4.10.0: Settings → Backup → Practise a recovery. A new empty wallet, 12 words on paper, the wallet
is thrown away, and the paper has to bring back the same addresses (`RecoveryDrillTests`). No network, nothing stored.

**Roadmap:** item Q.5.

### 3.4 Honest swaps (exists)

**What exists:** swaps paid as quoted, followed to the end, with a price limit (N.9).

**Claim rule:** say what the route charges, what arrives and when a refund starts. Do not say "best rate"
unless a test compares rates across routes.

### 3.5 Things not to build for numbers

- New coins added only for the count. Every coin must meet the full cycle in ROADMAP §4.
- Features that need a server the project runs. The project runs no servers (LOCAL-FIRST).
- Anything described as "anonymous" or "untraceable" (STANDARDS §2).

---

## 4. The quality bar

Each target says where it is measured. Where a target cannot be measured in CI, the device check is named.

| Area | Target | Measured by | Today |
|---|---|---|---|
| Unlock, from Enter to a responsive window | window responds within 1 s after key derivation; full view within 3 s on a typical desktop | `UnlockPerformanceTests` (view-model part) and the headless harness (window) | headless 2026-12-25 (Release, i5-12450H): unlock 0.4 s; not yet measured with a visible window |
| Derivation itself | a deliberate cost; not a target to remove | the Argon2id parameters are in the source and in PSB | 128 MiB, three passes, two lanes (vaults created before 4.10: 64 MiB, four passes) |
| Cold start to the first screen | under 3 s on a typical desktop | timing in the UI harness (`Umbrella.Wallet.UiTests`) | headless 2026-12-25: the first window in 1.3 s; not measured with a visible window |
| Parsers and attack surface | fuzzing for PSBT, BIP21, address decoding and Zcash transactions, run in CI | a fuzz project and the OpenSSF Scorecard "Fuzzing" check | seeded fuzzing in CI for PSBT, BIP21, 11 address formats, server transactions, TON cells and Polkadot metadata (`OutsideDataFuzzTests`, `ParserFuzzTests`); the wallet builds Zcash transactions and never parses one; no coverage-guided fuzzing |
| Accessibility | WCAG 2.2 AA on the home, send, receive and security screens | contrast and focus checks in the UI harness; a manual pass per release | contrast and Tab reach tested in every theme (`AccessibilityTests`); no pass with a screen reader yet |
| Onboarding | from install to a first test send in at most three steps, with a small test amount suggested | a scripted walk-through in the UI harness | three steps exist; the test amount is suggested in text |
| Localisation | every user-visible string in six languages | the existing localisation test | done |
| Honesty of claims | no absolute claim in UI or store text | the existing wording test (`L.2`) plus review against STANDARDS §2 | done for the words the test knows |
| Release | signed checksum list, attestation, SBOM, Security section in the notes | `verify-published-release.sh` and RELEASE_CHECKLIST | done |

---

## 5. Claim rules for this product

These apply to the README, the site, the release notes and the first-run text.

1. A claim is a sentence a reader could check. Each one points at its proof (STANDARDS §3).
2. Use the PSB labels only where the proof is linked (STANDARDS §4).
3. Do not use the words forbidden by STANDARDS §2. For the wallet, the most likely slips are "private", "anonymous",
   "secure" and "audited".
4. A feature that is not finished is described as planned, with its roadmap ID.
5. A quality target is a claim too. Publish it only with its measurement.

---

## 6. Plan

Dates are targets. Each item has an ID in ROADMAP §1 or §4, and this document is updated when one closes.

### 30 days (to 2026-12-14)

| Item | Owner | Done when |
|---|---|---|
| Q.3 / N.3: measure unlock, move synchronous work off the UI thread | maintainer | a table in the PR; targets met or a dated plan |
| N.4: panic password note in the release notes | maintainer | in the notes |
| M.6: first monthly documentation review | maintainer | done 2026-12-25, later than planned |

### 60 days (to 2027-01-14)

| Item | Done when |
|---|---|
| Q.4: live route line under each send and receive action | done after 4.10.0: built from the send gate's state (`RouteLineTests`), with the first server named (`PaymentServerTests`) |
| Q.5: recovery drill with a test wallet and no network | done after 4.10.0 (`RecoveryDrillTests`) |
| Fuzzing for PSBT, BIP21, address decoding and Zcash transactions | partly: seeded fuzzing runs in CI (§4); a coverage-guided fuzz project is open |
| R.4 first step: which installer files reproduce, and what is missing | done: [BUILD_VERIFY.md §D](BUILD_VERIFY.md#d-build-it-yourself) |

### 90 days (to 2027-02-14)

| Item | Done when |
|---|---|
| R.3: scope of an external review of key handling sent to two firms | scope and quotes in the repository; status changes to `AUDIT:PLANNED` |
| R.1: Windows certificate from a certificate authority | signed release built with it; SmartScreen warning check recorded |
| P2.6: cold signing with a phone, threat model first | threat model merged; prototype behind a flag; not announced until tested on devices |
| WCAG 2.2 AA on the four main screens | checked in the UI harness and by hand |

---

## 7. What this document does not show

- The unlock timings were measured without a visible window, on one computer. They are not what every person will feel.
- The phone-signing flow is a design direction, not a design. It needs its own threat model.
- The competitor comparisons are the maintainer's reading of public features. They are not a survey, and
  they must be re-checked before any public comparison is written.
- This review covered the roadmap, the standard and the public documents. It did not re-read THREAT_MODEL,
  12-coins-and-chains, BUILD_VERIFY or HARDWARE_WALLETS in full. Those need the monthly review (M.6).

---

📖 Back to [Documentation Index](INDEX.md)
