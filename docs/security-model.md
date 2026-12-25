# Security model

What Noro protects, how, and — the part most wallets skip — what it explicitly does **not**
protect you from.

If you only read one section, read [What this does not protect you from](#what-this-does-not-protect-you-from).

## Threat model

Noro is built for someone who assumes the network is hostile and the service is not on their side.

| Adversary | Covered? | How |
|---|---|---|
| A service that wants your identity | ✅ | There is no service. No account, email, phone, or KYC. |
| A block explorer profiling you by IP | ✅ | Bundled Tor (in the APK too) + a kill-switch that fails closed; a separate circuit per kind of request. |
| Someone who steals the vault file | ✅ | Argon2id (m=128 MiB) → AES-256-GCM. Brute force is expensive by design. |
| Someone who steals the whole laptop, locked | ✅ | Auto-lock on idle and on minimise; the seed is not at rest in memory. |
| Screen recording / screenshots of your seed | ✅ | Seed and key screens set `WDA_EXCLUDEFROMCAPTURE` (Windows) and `FLAG_SECURE` (Android). |
| Chain analysis linking your coins | ⚠️ Partly | Coin control, fresh change addresses, Privacy Radar warns you. It informs; it cannot undo a public ledger. |
| Address-poisoning / lookalike addresses | ⚠️ Partly | Poisoning defence, EIP-55 checksum warnings, first-time-recipient notice. |
| A fake token posing as USDT, ETH, … | ✅ | Tokens are priced on their contract, never their ticker; an impostor is worth nothing and folded away with the spam. |
| A swapped or forged download | ⚠️ Mostly | Signed builds (Windows self-signed for now, Android stable key), build attestations, SBOM, immutable release tags — if you check them. Since the Beta of 10 December 2026, updates made inside the wallet check the project's signatures themselves. See [BUILD_VERIFY.md](BUILD_VERIFY.md). |
| A web page talking to the local Monero service | ✅ | Random Digest login since 2026-10-07; before that there was none. |
| Malware already running as you | ❌ | See below. |
| Someone who has your 24 words | ❌ | Those *are* the wallet. |
| $5 wrench | ⚠️ Partly | A duress password opens a decoy wallet. It does not hide that other wallets exist on the machine, nor help if you are watched typing. |

## Cryptography

| Layer | Choice | Why |
|---|---|---|
| Entropy | OS CSPRNG, 256-bit | `RandomNumberGenerator`, never `System.Random` |
| Seed | BIP39, 24 words | interoperable with every major wallet |
| KDF | Argon2id, m=128 MiB, t=3, p=2 (vaults created before 4.10: m=64 MiB, t=4) | memory-hard: GPU/ASIC brute force stops being cheap |
| Vault cipher | AES-256-GCM | authenticated — a tampered vault fails to open rather than decrypting to garbage |
| Associated data | versioned | a vault from an older format cannot be silently reinterpreted |
| Derivation | BIP32 / BIP44 / BIP84, SLIP-0010 ed25519, BIP32-Ed25519, Monero's scheme | per-chain standard, each pinned to official vectors |
| Signing | NBitcoin, Nethereum, BouncyCastle ed25519 | the chains' own reference implementations — no hand-rolled curve maths |

### Key handling

Private keys are derived when needed, used, and zeroed immediately. They are never written to disk,
never logged, and never placed in a field that outlives the operation.

The one thing that lives longer is the decrypted seed while the wallet is unlocked — it has to, to
derive an address. Auto-lock and `Ctrl+L` exist to bound that window.

**Never log a seed, a private key, or a raw signed transaction.** There is no debug flag that turns
this on. If you are adding logging to the send path, log the *decision*, not the material.

## Network

Everything that leaves the machine goes through one Tor-aware HTTP client.

```mermaid
flowchart LR
    APP["wallet"] --> HTTP["PublicHttp"]
    HTTP -->|"Tor on"| TOR["bundled Tor :9250"] --> NET["explorers / RPC"]
    HTTP -->|"Tor off"| NET
    HTTP -->|"kill-switch on, Tor unavailable"| BLOCK["request does not happen"]

    classDef stop fill:#2E1013,stroke:#EE3244,color:#fff
    class BLOCK stop
```

- The bundled Tor runs on **port 9250**, deliberately not 9050, so a Tor Browser you already have open
  is untouched.
- The **kill-switch** makes failure closed. Without it, "Tor is having a bad day" silently becomes
  "your IP went to the explorer".
- Turn Tor on **before unlocking** if you don't want your addresses queried over clearnet even once.

### What leaves, and what never does

| Never leaves the device | Leaves (to public explorers / RPCs) |
|---|---|
| Seed phrase | The addresses you look up |
| Private keys | Transactions you broadcast |
| Vault password | Price lookups |
| Private transaction notes (encrypted in the vault) | |

No telemetry. No analytics. No crash reporting. No "anonymous usage statistics". Nothing is phoned
home, because there is nowhere to phone.

### NFTs, deliberately text-only

NFTs are listed by name and count. Their images are **not** fetched, because an image URL is usually
an IPFS gateway or a third-party CDN that would learn your IP and which NFT you hold. Nicer-looking
grid, worse privacy. We chose privacy, and this is the kind of trade-off that should be stated rather
than assumed.

## Monero specifics

Monero runs the real `monero-wallet-rpc` as a local child process bound to **loopback only**. It is
never exposed on a network interface, and loopback is not trusted either: until 4.10.0-beta.3 it ran
with `--disable-rpc-login`, so a web page could have sent the open wallet a `sweep_all` through a
cross-site POST, which browsers send to 127.0.0.1 without asking. It now runs behind a random HTTP Digest
login that the daemon writes to a file only your account can read. Balance computation happens on your machine because no explorer
can do it for you — which is exactly why Monero is private, and why its balance is slower to appear
than the others.

The Monero **spend key** is as sensitive as your seed phrase. Settings → Monero → Reveal keys is
capture-protected for the same reason the seed screen is.

### The remote node

A Monero wallet cannot read the chain on its own — it asks a node, and unless you run one, that node
is somebody else's machine. This is the most consequential setting on Monero and the easiest one for
a wallet to make silently. Noro did exactly that until this was added; now **Settings → Privacy →
Monero node** names the machine being asked, offers alternatives, and takes a custom `host:port`
including a `.onion`.

What the node observes: the connecting IP (an exit node when Tor is on), that it belongs to a Monero
wallet, roughly which block range it requested, when it is online, and which connection a submitted
transaction entered the network through.

What it does not observe: the keys, the balance, the addresses, or the amounts. Those stay local, and
Monero encrypts amounts on the chain itself.

Two refusals are enforced rather than warned about, both fail-closed:

- A `.onion` node with Tor off is **not** attempted, and is **not** silently swapped for a clearnet
  one. Substituting a different operator behind the user's back is the behaviour this feature exists
  to end.
- Any node while the Tor-only kill-switch is armed and Tor is down is refused outright, because
  connecting would hand out the exact IP the kill-switch exists to hide.

`MoneroNodeTests` pins both refusals, along with the address parser — a mistyped node is not merely a
wallet that never syncs, it is a stranger answering for the chain.

## Choosing who answers for each chain

The node picker exists for every chain, not just Monero: **Settings → Privacy → Where each chain is
read from**. Pick a different company, or point the wallet at a server you run.

Three rules hold it together:

**Plain `http://` is refused** for anything but loopback and `.onion`. Someone deliberately choosing
their own endpoint *for privacy* and sending every address they own in clear would have made things
worse while believing they had made them better — and is the least likely person to notice. Loopback
never leaves the machine; `.onion` is encrypted by Tor itself.

**An Electrum server follows the same rules.** `tcp://` is allowed only where `http://` is. Its TLS certificate must
be trusted by the system or be the one whose SHA-256 is written in the address; there is no way to skip the check.
The connection takes the route HTTP takes: the proxy, the circuit per purpose and the kill-switch
(`ElectrumServerTests`).

**Credentials in a URL are refused**, because every hop along the way records the URL.

**A chosen server is never silently replaced.** With no choice made, the shipped Esplora instances
fall back to one another, and Bitcoin and Litecoin to Bitcore and BlockCypher as well — one being
rate-limited should not leave the wallet with no Bitcoin balance at all, and that is not hypothetical: Blockstream was returning 429 while two other instances answered
the same question identically. But once the *user* picks a server, there is no fallback. Rerouting
their addresses to the default is exactly what choosing was meant to prevent; the scan reports
"unknown" and they decide. Same rule as a chosen Monero node.

An endpoint stored in settings is re-validated on load, not trusted because it was written earlier —
the settings file is plain text and editable by anything running as the user.

## Who the wallet talks to

The keys stay local. That is true, and every wallet says it. The part usually left unsaid is that a
wallet still has to **ask somebody what is on the chain** — and on a transparent chain, asking means
handing over the very address you were trying to keep to yourself. Whoever answers *"what is the
balance of bc1q…"* now knows that address belongs to a wallet, and can tie every address asked about
in one session to one person.

**Tor hides the IP. It does not un-send the address.**

So Settings → Privacy carries the full list: every server, who runs it, why it is contacted, and what
it learns. Entries are marked by whether they are called automatically, only when you do a specific
thing, only if you connect an account yourself, or never at all (a block explorer the wallet links to
but never calls).

`NetworkCounterpartyTests` scans the source for hostnames in URLs and fails the build if one is not
declared in `NetworkCounterpartyCatalog` — and fails the other way too, if the catalog lists a host
the code no longer uses. A transparency page that can silently fall behind the code is worse than
none, because it reassures without being true, and the person reading it is reading it because they
need the truth.

The catalog's own claims are checked for coherence as well: a link-only host may not be listed as
learning anything, anything the wallet actually calls must admit to learning at least the IP (there
is no such thing as a request that reveals nothing), a price feed may not be marked as seeing
addresses, and only an opt-in exchange connection may be marked as holding credentials.

## Deleting everything

Settings → Danger zone wipes this device's copy: the encrypted seed, every additional wallet, settings
and profile images, watch addresses, saved exchange keys, the **address book**, **private transaction
notes**, the activity log, each wallet's kept transaction history, cached balances and prices, and the
Monero wallet. The app itself and the
bundled Tor client remain.

Two of those were missing until 4.7, and they were the wrong two. The address book is the list of
people the user transacts with — stored in **plain text** — and the notes are what they wrote about
their own transactions. Both survived a delete. Somebody erasing their wallet under pressure would
have left behind exactly the part that names their counterparties.

`DataWiperCoverageTests` scans the source for every path written under the data root and fails the
build if the wiper does not handle it. A new store cannot be added without either being wiped or being
named as a deliberate exception. Proven by removing the address book from the wiper: two tests fail.

The address book is no longer plaintext while the wallet is installed: it is sealed with AES-GCM under
a key derived from the seed (`address-book.bin`), and a pre-4.7 plaintext book is migrated on the first
unlock and then deleted. The wipe still removes either file.

A wipe also forgets, in memory, what named the wallet — its name, the watchlist, the profile and
lock-screen pictures, the run of failed unlocks. Before 2026-10-16 they stayed in memory and the next
save of any setting wrote them back into the file the wipe had just removed. Language, look and the
network settings stay, so a restore made straight afterwards does not quietly drop Tor.

## The panic password

Settings → Security can set a **panic password**. Typed on the unlock screen in place of the wallet
password, it runs the same wipe as Delete everything, says nothing, and the app opens on its first-run
screen — what a fresh install shows. The recovery phrase restores everything afterwards. It is the
other half of the duress password: that one is for being made to open the wallet, this one for the
device being about to be taken.

- **Deniable.** The check is a salted PBKDF2-SHA256 hash in `unlock-guard.bin`, a file every install
  has; with no panic password it holds random bytes of the same size. The screen never says whether one
  is set, and setting or removing one is not written to Activity. The hash guards a trigger, not a key —
  brute-forcing it would reveal the password that erases the wallet, nothing that opens it.
- **It cannot misfire on a wallet.** It is refused if it opens any vault on the device — either slot of
  every wallet, removed wallets included, since those can be put back — and setting or removing it
  takes the wallet password. Every password chosen afterwards (a new wallet, an import, a reset, a
  changed password, a decoy) is refused if it is the panic password.
- **Forced mistakes do not block it.** It is checked before the unlock throttle, so the wait that
  follows a few wrong guesses does not stand between the user and the wipe.

What it does not do, stated on the card: it cannot be undone; it erases only this device, not copies
of the data folder made earlier, backups or other devices; it does not remove the app; it does nothing
about somebody watching the password being typed. `PanicPasswordTests` proves the wipe and, mostly,
what never wipes — the real password, the decoy, a password that opens a wallet; disabling the unlock
check or the "opens a wallet here" refusal fails exactly the tests that cover them.

## Code that waited for proof, and what it took

Three pieces of the wallet were once written and tested against published vectors but deliberately
left unwired. All three are wired now. What had to be true first:

| | Now |
|---|---|
| Taproot (BIP-86) | **Found, shown and spent; not issued.** `m/86'` is scanned beside `m/84'`, and key-path inputs pass NBitcoin's consensus check before anything is broadcast. Receive addresses stay BIP-84, so the wallet still hands out nothing an older scan could miss. `TaprootSupportTests` pins all three BIP-86 vectors. No Taproot spend has been broadcast from this build yet — make the first one small. |
| `Erc20Transfer` | Sends any held ERC-20, routed by contract and never by ticker, scaled by the decimals the contract reports (unknown decimals refuse the send). No mainnet send has been made from this build — make the first one small. |
| `DeniableVaultFormat` | The vault format for **every** wallet, so setting a decoy password does not change the file's shape. A legacy vault is migrated on unlock: written to a temporary file, reopened, compared seed-for-seed, and only then moved over the original. |

The pattern stays. The half that is hard to get right — encoding, derivation, a storage format — is
finished and reviewable on its own; the half that touches somebody's money waits until its whole path
is proven. Shipping Taproot derivation without the scanner would have meant a user receiving Bitcoin to
an address the wallet could not see.

## What this does not protect you from

Being direct about this is the point.

**Malware running as your user.** If something is already executing on your machine with your
privileges, it can read your keystrokes, your clipboard, and the wallet's memory while it is unlocked.
No desktop wallet solves malware in the user session alone. Prefer a **hardware wallet** for serious
amounts; Noro’s interim path is Bitcoin **PSBT** (H.1). USB Ledger/Trezor is roadmap **H.2** —
see [HARDWARE_WALLETS.md](HARDWARE_WALLETS.md).

**Losing your 24 words.** If you lose both the words and the vault password, the funds are gone.
Nobody can recover them. That is the same property that means nobody can freeze them.

**A transparent blockchain.** Tor hides your IP from an explorer. It does not make Bitcoin private.
BTC, ETH, LTC, DOGE, BCH, TRON and Zcash-transparent are **public ledgers** — anyone can read them
forever. Privacy Radar tells you what a given send reveals; it cannot make a public ledger private.
If you need real on-chain privacy, use Monero.

**Coercion.** If somebody forces you to open the wallet, it opens. A duress password that opens a
decoy wallet is on the roadmap and is not shipped — this page will say so until it is.

**Zcash is transparent-only here.** Shielded addresses are not implemented. It is listed that way in
the wallet rather than implying privacy that is not there.

**No external audit yet.** 526 offline tests, public CI, CodeQL and secret scanning are real evidence
but they are not an audit. An audit is on the roadmap. Until it happens, this page will not claim one.

## Reporting a vulnerability

Please report privately:
**[github.com/Altumptic/Noro/security/advisories/new](https://github.com/Altumptic/Noro/security/advisories/new)**

Do not open a public issue for anything that could put funds at risk. See [SECURITY.md](../SECURITY.md)
for scope, expected response time, and what counts as in-scope.

## For reviewers: where to look first

If you are auditing this and have limited time, these are the paths where a bug costs money:

| Priority | Path |
|---|---|
| 1 | `Core/Utxo/HdUtxoSpender.cs` — input selection and change |
| 2 | `Core/Derivation/` — every address the user is told to use |
| 3 | `Infrastructure/EncryptedFileSeedVault.cs` — the vault format |
| 4 | `Core/Amounts/AmountInput.cs` — the "0,5 is not 5" boundary |
| 5 | `Infrastructure/Network/PublicHttp.cs` — the single network chokepoint and kill-switch |
| 6 | `App/ViewModels/MainViewModel.Send.cs` — review → confirm → broadcast |

---

📖 Back to [Documentation Index](INDEX.md)

