# Threat model: cold signing with a phone

**Status:** design, 2026-12-23. Roadmap P2.6. Steps 1 and 2 of the work, and the format of step 3, are code without a screen; nothing here is a feature you can use today.
**Audience:** whoever writes P2.6, and whoever reviews it. Each requirement (C-…) must have its test before the
feature leaves its flag.

The idea: the computer holds no keys. It builds a Bitcoin payment as a PSBT and shows it as a QR code. A phone that
holds the keys reads it, shows what it does, signs it, and shows the answer as a QR code.

**What it protects against:** a computer that is fully compromised cannot spend the money. **What it does not:** it
cannot stop a person from approving the wrong address, and it moves the keys to a phone, which can be compromised too.

## Who is trusted

| Part | Trusted with | Not trusted with |
|---|---|---|
| Computer | Nothing that can lose money | Amounts, addresses, fees, change, coin values: the phone checks each one |
| Phone | The keys, the review, the decision to sign | Balances and network: it has none |
| QR codes | Nothing | They are the attacker's channel into the phone |
| Servers | Nothing new | The computer asks them, as now |
| Person | Comparing the address on the phone with what the payee gave | — |

Assumed: the phone's system is not compromised, and the Noro APK on it is genuine (its signature is checked by hand
against the published certificate).

## What exists today, and why it is not enough

| Part | Today | Gap for a cold phone |
|---|---|---|
| Building the PSBT | `WatchPsbt` builds it from a watched account, names the key paths and, for Bitcoin, includes the previous transactions (`WatchPsbtTests`) | None for the computer's side of C-2 |
| Review | `PsbtReviewer` refuses anything that differs from the wallet's own scan of the chain | `ColdReviewer` proves values from the previous transactions instead (`ColdReviewerTests`). No screen calls it yet |
| Signing | `HdUtxoSpender.SignOwnInputs` signs only inputs the scan found, at its values | The same: it needs coins proved another way |
| Reading a PSBT | `PsbtCodec`: 1,000,000 bytes at most, fuzzed | Parts of a QR sequence are a new parser (C-9) |
| Phone | Android manifest asks for the network only | The camera is a new permission, asked only when a scan starts |

## Attacks from the computer

| # | Attack | Answer |
|---|---|---|
| A1 | Swaps the payee's address before building the PSBT | The phone shows the whole address. The person compares it with the payee's message, **not** with the computer's screen (C-4) |
| A2 | Misstates what a coin is worth, so the difference goes to the fee | For SegWit v0 the signature covers only its own input's amount, so two rounds with different false amounts can burn money. The phone needs the whole previous transaction of every input and checks its hash (C-2). Taproot signatures cover every amount and script, so a false one gives a signature the network rejects |
| A3 | Labels its own address as "change" | The phone derives the change address from its own keys and compares scripts. The path in the PSBT is only a hint where to look (C-3) |
| A4 | Sends change to a real address of the phone, but at an index nobody will scan | Change counts as change only within the gap limit of the known indexes; else it is shown as a payment to an unknown place and refused (C-3) |
| A5 | Asks for a signature that covers only a part (`NONE`, `SINGLE`, `ANYONECANPAY`) and rewrites the rest | Refused. The review refuses these already (`PsbtTests`) (C-5) |
| A6 | "It failed, sign again" with other coins, then broadcasts both | The phone keeps what it signed. A second payment to the same address that does not spend one of the first one's coins gets a full warning: both can be paid (C-6) |
| A7 | Asks for an absurd fee | The fee is exact once C-2 holds. Shown in BTC and as a share of the payment; above 500 sat/vB, or above a tenth of the amount, a second confirmation (C-7) |
| A8 | Shows a false receive address, so incoming money goes to the attacker | "Check an address" on the phone: scan it, and the phone says whether its keys own it (C-8) |
| A9 | Gives a false account key at pairing | Pairing goes one way, from phone to computer. Then the first receive address is compared on both screens (C-8) |
| A10 | Holds the signed payment back, or sends it months later | Cannot be prevented: a signed payment is valid until one of its coins is spent. The phone says so. To cancel, spend one of those coins elsewhere |
| A11 | Lies about balances | Costs no money by itself. The phone never shows a balance |
| A12 | Learns every address of the account | True, and inherent: the computer holds the account's public key. Said at pairing |

## Attacks through the QR code

| # | Attack | Answer |
|---|---|---|
| B1 | A malformed or huge code crashes or stalls the phone | Limits before allocation: number of parts, bytes per part, 100,000 bytes in total. A larger payment goes as a file. Seeded fuzzing in CI like the other parsers (C-9) |
| B2 | Parts of two payments are mixed | Every part carries the total and the start of the payment's SHA-256 (128 bits); a part of another payment is refused, and the whole is checked before parsing (C-9) |
| B3 | The code carries something else: a link, a phrase, an account key | One format on this screen. Nothing else is opened, followed or saved (C-9) |
| B4 | The picture decoder itself has a flaw | It is the only code that reads the camera image. Prefer managed code; if it is native, pin it by hash like Tor and Monero, and list it in the SBOM (C-10) |
| B5 | Someone films the QR codes | They hold no keys. They do show the amounts and addresses, and a filmed signed payment can be broadcast by anyone, which pays the same payee |

## Attacks on the phone

| # | Attack | Answer |
|---|---|---|
| D1 | The phone is online, so malware on it can send the keys out | "Cold" is only as true as the phone is offline. The app cannot prove that it is. It checks that no network is active before showing the signing screen, and calls the mode "second device" unless flight mode is on (C-1) |
| D2 | An overlay or screen capture on the phone | `FLAG_SECURE` is used for secret screens today; signing screens get it too, and touches through an overlay are ignored (C-11) |
| D3 | The phone is lost or stolen | The vault is the same as today: Argon2id and AES-256-GCM. The paper phrase restores it. The computer alone can neither spend nor recover |
| D4 | The phrase was used on the computer before | Then nothing is cold. The mode starts only with a phrase made on the phone; a typed phrase is accepted with a warning that names this (C-12) |
| D5 | A tampered build leaks the key inside signatures | Signatures use deterministic nonces (RFC 6979 for ECDSA), and the computer can check the signature but not the nonce. The defence is the APK's origin. The APK is not reproducible yet (R.4), and this stays open |

## Requirements

| ID | The phone must | Test |
|---|---|---|
| C-1 | sign only while no network is active; never ask a server anything on this path | network handler that fails the test on any call |
| C-2 | refuse a PSBT whose inputs do not all carry the full previous transaction with the right hash, Taproot included, so there is one rule | values changed by 1 satoshi; a wrong previous transaction; none |
| C-3 | sign only inputs its keys own, and call an output change only when it derived that script itself within the gap limit | false path; a foreign change address with a true-looking path; an index beyond the gap |
| C-4 | show every output that is not its own in full, grouped in fours, before the button works | UI test: no output is cut or hidden |
| C-5 | sign with `ALL` (Taproot: `DEFAULT`) only | the cases in `PsbtTests` |
| C-6 | remember signed payments and warn when a new one can be paid as well | two PSBTs to one payee without a common coin |
| C-7 | show the exact fee, and ask twice when it is absurd | thresholds on both sides |
| C-8 | give the account key out, never take one in, and check any address against its own keys | an address of another wallet; index 0 on both screens |
| C-9 | bound and verify a QR sequence before parsing it | fuzzing; mixed parts; missing parts; too many |
| C-10 | keep the picture decoder small, pinned and listed | SBOM and hash check in CI |
| C-11 | protect the signing screen from capture and overlays | on a device |
| C-12 | say plainly when a phrase was typed in instead of made here | UI test |

First version: Bitcoin only, one key, no foreign inputs. A PSBT with an input the phone does not own is refused.

## What the computer checks when the answer comes back

The signed PSBT must be the same transaction it asked for: same id before signatures, same inputs and outputs. It
verifies every signature, then broadcasts through the same route check as any send (`SendTransportGate`).

## Order of work

1. ✅ `WatchPsbt` includes previous transactions, checked against the scan.
2. ✅ `ColdReviewer`: C-2, C-3, C-5 and the warnings of C-7, offline, on top of `PsbtReviewer`. Asking twice (C-7) belongs to the screens.
3. ✅ QR sequence, with fuzzing (C-9): `QrSequence`, a format of our own between two copies of Noro. Hardware wallets use other
   formats (BC-UR, BBQr), and supporting them is separate work. Next: the decoder choice (C-10).
4. The two screens behind a flag, then C-6, C-8, C-11 and C-12.
5. A test on two real devices with a small amount. Only then the flag goes and the feature is named anywhere.

**What may be said then:** "The computer never has the keys. The phone checks the amount, the address, the change and
the fee by itself." Not "unhackable", and not "cold" for a phone that stays online.

## See also

[THREAT_MODEL.md](../THREAT_MODEL.md) · [HARDWARE_WALLETS.md](HARDWARE_WALLETS.md) · [PRODUCT-QUALITY.md §3.2](PRODUCT-QUALITY.md#32-cold-signing-with-a-phone-new) ·
[BIP-174](https://github.com/bitcoin/bips/blob/master/bip-0174.mediawiki)
