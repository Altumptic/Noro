# Coordinated disclosure

How Phobia Wallet handles privately reported vulnerabilities.

**Canonical user-facing policy:** [../SECURITY.md](../SECURITY.md)

## Channels

| Channel | Use |
|---------|-----|
| [GitHub Security Advisories](https://github.com/Altumptic/Phobia-Wallet/security/advisories/new) | **Preferred** — private by default |
| [t.me/PhobiaStat](https://t.me/PhobiaStat) | Only to ask for a private channel; no details in public |
| Public GitHub Issues | **Forbidden** for security bugs |

## Timeline (targets)

| Step | Target |
|------|--------|
| Acknowledge receipt | ≤ **72 hours** |
| Assessment + fix timeline | ≤ **7 days** |
| Critical | notice with a mitigation ≤ **72 hours**, fixed release ≤ **7 days** |
| High | notice ≤ **7 days**, fix ≤ **30 days** |
| Medium | fix ≤ **90 days** |
| Disclosure date | agreed with the reporter |
| CVE | Requested when severity ≥ High and appropriate |
| Public credit | Unless the reporter opts out |

## Reporting to the authorities (Cyber Resilience Act)

Article 14 of Regulation (EU) 2024/2847 has applied since 11 September 2026 to manufacturers of products
with digital elements. Phobia is free, open-source software; whether that makes its maintainer a
"manufacturer" has not been decided by a lawyer, so the procedure is followed **as if it did**. It covers an
**actively exploited vulnerability** and a **severe incident** affecting the security of the product (for
example, a stolen signing key).

| When, counted from the moment the maintainer knows | What | Where |
|---|---|---|
| ≤ **24 hours** | early warning: what is affected, and in which EU countries it is known to be available | ENISA's single reporting platform, to the CSIRT designated as coordinator |
| ≤ **72 hours** | notification: the nature of the exploit or incident, measures taken, what users can do | the same |
| ≤ **14 days** after a fix is available (vulnerability), or **1 month** after the notification (incident) | final report: severity, impact, the fix | the same |
| Without delay | tell users what happened and what to do | release notes, the advisory, [t.me/PhobiaStat](https://t.me/PhobiaStat) |

This has never been used or rehearsed. Official text:
[eur-lex.europa.eu/eli/reg/2024/2847](https://eur-lex.europa.eu/eli/reg/2024/2847/oj).

## Scope

In scope: vault crypto, key derivation, Tor/kill-switch bypasses, send-path integrity, release
supply-chain issues in this repository’s published artifacts.

Out of scope (examples): social engineering of end users; compromised user devices (malware); third-
party explorers the user chose; transparent-chain analysis that any observer can do.

## After fix

1. Ship a release the usual way ([docs/RELEASE_CHECKLIST.md](../docs/RELEASE_CHECKLIST.md)): signed checksum
   list, attestations, SBOM, and a **Security** section in the release notes naming the fix.
2. Publish / update the advisory.
3. Add a row to [VULNERABILITY_HISTORY.md](VULNERABILITY_HISTORY.md) and `SECURITY.md`.

Good-faith research within this policy is covered by the safe harbour in [SECURITY.md](../SECURITY.md#safe-harbour).

Bug bounty: **currently unfunded** — see [SECURITY.md § Bug bounty](../SECURITY.md#bug-bounty).

---

📖 Back to [Documentation Index](../docs/INDEX.md)
