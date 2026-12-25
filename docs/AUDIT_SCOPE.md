# External security review: scope

**Status date:** 2026-12-25 · **Roadmap:** R.3 · **State:** `AUDIT:NONE` — this is the scope to send to
reviewers, not a review that has happened.  
**Related:** [AUDIT_STATUS.md](../AUDIT_STATUS.md) · [PSB.md](PSB.md) · [THREAT_MODEL.md](../THREAT_MODEL.md) ·
[SECURITY_REVIEW.md](SECURITY_REVIEW.md) · [PRODUCT-QUALITY.md](PRODUCT-QUALITY.md)

This page says what an independent firm is asked to review, what it is given, and what the project
publishes afterwards. It is written so that two firms can quote the same work. Line counts are for the
C# sources at tag `v4.10.4`, comments and blank lines included, and will be refreshed against the tag that is
reviewed.

---

## 1. Goal

Find the faults that would cost a user money or privacy:

1. a recovery phrase, a private key or a password leaving the device, or being readable from its disk;
2. a payment signed for an amount, an address or a fee other than the one the person reviewed;
3. a decoy (duress password) or hidden (passphrase) wallet revealing that the real wallet exists, or showing its
   records;
4. an update or a bundled helper (Tor, Monero) that is not the one the project published;
5. network traffic that reaches a server directly while the person chose Tor or a proxy.

A review that finds nothing in an area says what was checked and how. "No issues" without the method is not
accepted.

---

## 2. In scope

### Tier 1: keys and storage (must be reviewed)

| Area | Files | Lines |
|---|---|---|
| Vault: Argon2id, AES-256-GCM, the two-slot deniable file | `Infrastructure/EncryptedFileSeedVault.cs`, `Core/Seed/DeniableVaultFormat.cs` | 687 |
| Sealed records per wallet and secret (HKDF), atomic owner-only writes | `Infrastructure/SealedFile.cs`, `WalletDataKey.cs`, `AtomicFile.cs`, `LegacyRecords.cs` | 408 |
| Panic password, unlock throttle | `Infrastructure/PanicGuard.cs`, `Core/Safety/UnlockThrottle.cs` | 203 |
| Backups (export, verify, restore) and watch-only descriptions | `Infrastructure/VaultBackup.cs`, `WatchWalletFile.cs` | 587 |
| Phrases: BIP-39, Monero, TON | `Core/Seed/` | 841 |
| Derivation: BIP-32/44/49/84/86, SLIP-10, Cardano, Monero, TON | `Core/Derivation/` | 1,557 |
| Codecs: Bech32/Bech32m, BLAKE-256 | `Core/Codecs/` | 299 |

About 4,600 lines. Questions for this tier: key and nonce handling, zeroing of secrets, the deniability claim
of the vault file (can its size, timing or any other file show that a second slot is in use?), the record
separation between the real wallet and the decoy, and what remains readable on disk (PSB exception E-1).

### Tier 2: what is signed (must be reviewed for the chains named)

| Area | Files | Lines |
|---|---|---|
| UTXO: PSBT, coin selection, change, Taproot, PayJoin sender | `Core/Utxo/`, `Core/Psbt/`, `Core/Payjoin/` | 2,397 |
| Account chains: Ethereum and EVM networks, Solana and SPL/Token-2022, TRON, XRP, Stellar, NEAR, Cosmos, Decred, Nano, Zcash (v5 / ZIP-244) | `Core/Chains/` | 7,037 |
| Polkadot (sr25519, Merlin, metadata) | `Core/Polkadot/` | 1,701 |
| Send safety: destination checks, amount parsing, the transport gate | `Core/Safety/`, `Core/Amounts/` | 2,125 |
| Senders and staking: every `*TransactionSender`, `NanoSender`, `SplTokenSender`, the staking clients and `EthMessageSigner`. They take server answers and build what is signed | `Infrastructure/Network/` | 6,767 |
| Swaps: the address, memo and amount a provider returns become the payment | `Infrastructure/Network/*SwapClient.cs`, `SwapCatalog.cs` | 952 |

About 21,000 lines. Priority inside this tier: Bitcoin, Ethereum, Zcash, Solana and TRON, which carry most of
the value in use. The question for each: can the signed bytes differ from what the review screen showed?
The two latest payment findings (PHB-2026-15 on TRON, PHB-2026-16 on Dogecoin) were both in the senders.

### Tier 3: updates and the network (should be reviewed)

| Area | Files |
|---|---|
| Updates: signed checksum list (RSA-4096), pinned Authenticode certificate, install and roll-back | `Infrastructure/UpdateService.cs`, `ReleaseSignature.cs` (847 lines) |
| Shared HTTP client, Tor and proxy, the kill-switch, per-purpose circuits | `Infrastructure/Network/` (the `PublicHttp` class and `EmbeddedTorService.cs`) |
| Release pipeline: signing jobs, attestations, pinned helper downloads | `.github/workflows/release.yml`, `desktop/scripts/fetch-*.{ps1,sh}`, `publish-linux.sh` |

---

## 3. Out of scope

- The user interface's looks, and the view models except where they decide what is signed or stored.
- Third-party libraries themselves (NBitcoin, Nethereum, Konscious Argon2, Avalonia), the Tor and Monero
  binaries, and the public servers the wallet asks. Their pinning and use are in scope; their code is not.
- Android-specific storage beyond the shared code, until the phone build leaves Beta.
- Swap providers' and staking validators' own behaviour.

---

## 4. What the reviewer is given

- The tagged source and its build steps ([BUILD_VERIFY.md](BUILD_VERIFY.md)); the offline test suite (about 2,600
  tests) and the live checks, with how to run each ([WORKFLOW.md](WORKFLOW.md)).
- The threat model, the PSB self-assessment with its four dated exceptions, and every internal finding to date
  ([SECURITY/VULNERABILITY_HISTORY.md](../SECURITY/VULNERABILITY_HISTORY.md)).
- Test vectors and their sources for every signing path.
- A contact for questions during the review. No access to signing keys or user data is needed or given.

---

## 5. What is published afterwards

- The full report, including findings the project disagrees with, in [AUDIT_STATUS.md](../AUDIT_STATUS.md).
- For each finding: fixed (with the commit), accepted (with the reason and a review date), or disputed (with the
  reasoning).
- The tag that was reviewed. Later releases are not called reviewed; the README says which tag was.
- The label changes from `AUDIT:NONE` to `AUDIT:<firm>:<tag>` only for what the report covers.

---

## 6. Choosing a reviewer

- Published reports on wallets or cryptographic libraries, with findings, not only badges.
- Able to review C# and the cryptography named in Tier 1 (Argon2id, AES-GCM, HKDF, BIP-32, sr25519).
- Willing to have the full report published.
- A quote for Tier 1 alone, and for Tiers 1 and 2, so the review can be done in stages if the budget needs it.

## 7. Timeline

| Step | Target |
|---|---|
| This scope sent to at least two firms | 2026-12-31 |
| Quotes compared; firm and tag chosen | 2027-01-31 |
| Tier 1 reviewed | 2027-Q1 |
| Findings fixed and report published | within 30 days of the report |

Dates are targets set by the maintainer; they depend on budget, which the project does not have yet.

---

📖 Back to [Documentation Index](INDEX.md)
