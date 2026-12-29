# Request to OTF Security Lab (draft, not sent)

Apply at https://www.opentech.fund/labs/security-lab/ (needs an account). The form's questions could not be read
from outside, so paste the parts that fit its fields. Fill in the two [brackets] first.

---

**Project:** Noro, an open-source (MIT), non-custodial cryptocurrency wallet with Tor built in
**Repository:** https://github.com/Altumptic/Noro
**Request:** a free security audit of the parts that hold keys and build what is signed

**What it is and whom it protects.** Noro runs on Windows, Linux and Android (Beta). It needs no account, email or
identity check and sends no telemetry. A bundled Tor client has a kill-switch that fails closed and uses a separate
circuit for each kind of request. People whose payments are watched or blocked can hold and send their own funds
without an intermediary who knows them or can freeze them. A duress password opens a decoy wallet.

**Who uses it.** [Say honestly how many users you know of, and where they are. "A small early user base" is fine.]

**Why an audit.** It has had no external review and tells its users so. A fault here costs money or safety: a phrase
readable on disk, a decoy that reveals the real wallet, a payment signed differently from the screen, or traffic
that bypasses Tor.

**Smallest useful scope** (release `v4.10.4`, C#, line counts include comments and blank lines):

| Part | Lines |
|---|---|
| Keys and storage: vault (Argon2id, AES-256-GCM, deniable two-slot file), sealed records, backups, key derivation | about 4,600 |
| Transaction senders, staking and swap clients, which take server answers and build what is signed | about 7,700 |

If there is room for more: the rest of the signing code (about 13,300 lines), then the Tor routing and the updater.
Full scope: https://github.com/Altumptic/Noro/blob/main/docs/AUDIT_SCOPE.md

**What we found ourselves.** Every internal finding is public:
https://github.com/Altumptic/Noro/blob/main/SECURITY/VULNERABILITY_HISTORY.md. The two latest payment findings
were in the senders.

**AI assistance.** Much of the code, tests and documentation was written with AI coding assistants, which also did
the internal security reviews. No independent person has reviewed it. [Add what you check yourself before a release.]

**Terms.** We will publish the full report, including findings we disagree with, and name the reviewed tag.

**Contact:** security@altumptic.com
