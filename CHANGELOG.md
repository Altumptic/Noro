# Changelog

All notable releases of **Noro** (Phobia Wallet until 4.10.0-beta.10, Umbrella Wallet until 4.10.0).

Format follows [Keep a Changelog](https://keepachangelog.com/). Versioning follows [SemVer](https://semver.org/).

## [Unreleased]

### Changed

- **Support for Noro ends on 31 December 2026** (announced 27 December 2026). After that day there are no new
  versions and no security fixes. What to do: [README](README.md) and [altumptic.com/2027#tools](https://altumptic.com/2027#tools).

### Fixed

- **ZEC can be sent when Blockchair refuses.** Sending needed Blockchair's list of coins, and Blockchair blacklists
  busy IP addresses (Tor exits too), so a balance could be on screen and not be spendable. The coins now come from
  ZecBlock then, and a payment Blockchair gives no clear answer to is relayed there as well: the same signed
  transaction, so it cannot be paid twice. ZecBlock is also asked for the ZEC balance and history when neither
  Blockchair nor 3xpl answers. It learns the address it is asked about, and is listed in Settings → Privacy.

## [4.10.4] — 25 December 2026

A security release. **If you hold Dogecoin, or use a key file, update before the next payment or password change.**

### Security

- **A Dogecoin server can no longer turn your change into the miner's fee.** A Dogecoin signature does not cover
  what a coin is worth, so before signing the wallet now reads the transaction that made each coin and refuses
  when the value differs (`DogeCoinProofTests`). PHB-2026-16; versions 4.5.0 to 4.10.3 are affected. No exploitation
  known.
- **A lock during a password change no longer splits the wallets.** With a key file on, locking (idle, minimised,
  Ctrl+L) while the wallets were being rewritten could leave one without the key file and others on the old password.
  The passwords and the key file are now taken before the first wallet, and the form is emptied at lock
  (`KeyFileTests`). PHB-2026-17; versions 4.10.0-beta.7 to 4.10.3 are affected.

### Fixed

- **A balance no longer shrinks or disappears when a public server does not answer.** A scan that reached only some
  addresses never lowers a figure, and token and exchange rows stay, marked as last known.
- **Large hex balances read correctly.** One ETH could read as a negative amount.
- **The main Ethereum tokens no longer depend on one indexer:** they are read from the token contracts.
- **History on Optimism and zkSync Era reads again.** The explorers used before began answering programs with a
  bot check. Optimism (ETH and tokens) is now read from 3xpl, zkSync Era (ETH) from the network's own explorer API.

## [4.10.3] — 25 December 2026

A security release. **If you send TRX, USDT or another token on TRON, update before the next payment.**

### Security

- **A TRON server can no longer have the wallet sign a different payment.** TronGrid builds TRX and TRC-20 (USDT)
  transfers, and the wallet signed the id it returned without reading the transaction. It now decodes the transaction
  when it is prepared and again right before signing, and refuses unless it is one transfer from this wallet, to the
  recipient, for the amount and token in the review, with an id that is its own hash (`TronTransactionCheckTests`).
  PHB-2026-15; every version with TRON sends up to 4.10.2 is affected. No exploitation known.

### Fixed

- **Nano explorer links open again.** They point at Nanexplorer; the site used before stopped answering
  ([#226](https://github.com/Altumptic/Noro/issues/226)).

## [4.10.2] — 24 December 2026

### Changed

- **Where to write.** Security reports go to **security@altumptic.com** (with the PGP key) and everything else to
  **contact@altumptic.com**. They are in `security.txt`, SECURITY.md, CONTACT.md and the docs, in Settings → Guide (as text you
  can select and copy), and in the installer's publisher, support and contact fields. The wallet still opens only `https://`
  links, so an address is shown, not clicked.

## [4.10.1] — 24 December 2026

A point release: staking on NEAR, Cardano, Polkadot and TON, your own Electrum server, a number pad on the send form,
sealed address counters and (on Linux) sealed wallet names, easier-to-read themes, and a recovery practice. None of the
staking calls has been sent on mainnet from this wallet yet; each section says so.

### Added

- **A number pad on the send form** on a phone (Android, and the phone layout on a desktop). It only edits the
  amount box; the text it builds is read by `AmountInput` like a typed amount, and it refuses a second separator,
  a leading zero, more than 18 decimals and anything that is not a digit (`AmountKeypadTests`).

### Added

- **NEAR staking.** Stake with a validator's pool, unstake part or all, and withdraw about 30 hours later, on the
  Staking page next to TRX, SOL and ATOM. The calls are checked against three real mainnet transactions; no stake has
  been made from this wallet on mainnet yet.
- **Cardano staking.** Delegate the whole balance to a stake pool, claim the rewards, stop at any time; nothing is
  locked. The first delegation takes a refundable 2 ADA deposit and sets your governance vote to "abstain", without
  which Cardano does not pay rewards out. The transactions match Emurgo's cardano-serialization-lib byte for byte; none
  has been sent on mainnet from this wallet yet.
- **Polkadot staking** through nomination pools: join, add, claim, unstake, withdraw. The network sets how long
  unstaking takes (2 or 28 days), and the review shows it before you sign. The calls match polkadot.js; none has been
  sent on mainnet from this wallet yet.
- **TON staking** in the Ton Whales nominator pools: stake, unstake part or all, withdraw when the validation cycle
  ends. The pool's fees and smallest stake are read from its contract and shown before you sign. The pool's operator can
  change that contract; the guide says what this means. The messages match @ton/core; none has been sent on mainnet
  from this wallet yet.
- **Your own Electrum server for Bitcoin and Litecoin** (Fulcrum, electrs, ElectrumX), next to the Esplora option.
  A self-signed certificate is accepted only by its SHA-256. Setup: [guides/own-server.md](docs/guides/own-server.md).
  Tested against a server written for the tests; not yet run against a real one.

- **Practise a recovery** (Settings → Backup): the wallet makes an empty practice wallet, you write its 12 words down,
  it is thrown away, and the words on your paper have to bring it back. Works without a network; your wallet is not touched.

### Changed

- **The window answers sooner after the password.** Bitcoin-family scans and the history read worked out their addresses
  on the window's own thread. In the headless test the longest freeze at the first unlock went from 1.15 s to 0.3–0.65 s.

- **The connection line stands under every action that signs**: the send and swap reviews and staking, as well as Send
  and Receive. When a payment would be refused because Tor or the proxy you chose is not in use, it says so before you
  press Confirm. It is worked out from the same state as the refusal.
  The send review also names the server that is handed the payment first, or says that a random node of the network is.
- **Text is easier to read in every theme.** Hints inside fields, green amounts on the light themes and labels on
  blue buttons were below the 4.5:1 contrast that WCAG 2.2 AA asks for. A test now measures every text on nine screens
  in all eight themes, and checks that Tab reaches every control.

- **A Bitcoin PSBT made from a watch-only wallet carries the transactions its coins came from.** The signer can check
  every amount without a network, and old-style (1…) accounts can now be signed for at all. The wallet checks them
  against its own reading first and makes no PSBT when they disagree. Not yet tried with a real hardware wallet.

### Security

- **A Polkadot server can no longer crash the wallet** with a made-up description of its data. A false length asked
  for gigabytes of memory, and a type that contains itself was followed without end. Both are now refused.
- **The Linux download can be rebuilt bit for bit** from its tag, Tor and Monero included, so its checksum can be checked
  against the source and not only against the release page. CI packs every change twice and compares.
  How: [BUILD_VERIFY.md](docs/BUILD_VERIFY.md).
- **How many addresses a wallet has used is sealed with that wallet's own key**, on every system. It was one plain
  file for all wallets. That file is still read, and left in place: it can be what finds money on a far address.
- **Linux: wallet names, the watchlist, your servers and proxy are sealed** with a key in the desktop's keyring, as they
  already are on Windows and Android. Without a keyring they stay plain, readable by your account only.

### Fixed

- **A PSBT that asks for a signature over only part of the transaction is refused at the review**, with the reason. Signing
  it already failed, but the review offered the button.
- **Settings no longer says that Noro cannot show a Monero balance or send XMR.** It does both; the note
  beside the Monero keys was never updated.
- **Switching the theme recolours everything at once.** Statuses, the Market and Receive lists kept the old theme's
  colours until they were next refreshed, and could be hard to read.
- **"Tor is off" on the review no longer appears when your own proxy carries the payment.**
- **A long text pasted as an address no longer freezes the window.** The XRP check took nine seconds on 200,000 characters.
- **TON's price follows the coin's new name.** Toncoin was renamed Gram (GRAM) in mid-2026, and exchanges closed the old
  pair the wallet asked first. It now asks for GRAM, and POL for Polygon. A closed pair is no longer taken as a price.
  The coin is shown as Gram (Toncoin); its ticker here stays TON, the network's name.
- **TON: sending and history now use the server you chose for TON**, not only the balance. They went to toncenter
  whatever the setting said.
- **Cardano: a send whose connection breaks is no longer reported as failed.** The transaction may already be on its
  way, so the wallet now looks for it and says so when it cannot tell, instead of inviting a second payment.
- **Cardano: coins that also carry tokens are left alone.** A send that picked one was refused by the network.
- **Cardano: sends use the server you chose**, as the balance already did. They always went to Koios.
- **A server on this computer works with Tor on.** Its address was sent to Tor, which refuses such addresses.
- **"Test server" says when a Bitcoin or Litecoin server is on another network**, instead of reporting that it works.

## [4.10.0] — 23 December 2026

The first full release since 4.9.0: everything in the 4.10.0 betas below, and this since beta 10.

### Security

- **A new wallet's vault costs more to guess.** Its key is derived with 128 MiB of memory and 3 passes of Argon2id
  instead of 64 MiB and 4: about 1.6 times the time per guess on one test machine, and half as many guesses at once in
  the same memory (`scripts/bench-vault-kdf.py`). A wallet created earlier keeps its old setting until you set or remove a key
  file: the file cannot say whether its second slot holds a wallet, so it is never rewritten on unlock.
  **Noro before 4.10.0 cannot open a vault or a backup made by this version.**
- **PHB-2026-14 (Medium): the Monero service now follows a route change.** `monero-wallet-rpc` takes its route
  once, when it starts. Switching Tor on, arming Tor-only or setting a custom proxy while it ran left it talking to
  its Monero node from your real IP address, while the rest of the wallet had moved to Tor. It is now stopped when the
  route changes and started again on the new one; with Tor-only on and Tor down it stays off and says why.
  Details: [SECURITY/VULNERABILITY_HISTORY.md](SECURITY/VULNERABILITY_HISTORY.md).
- **Building the wallet reports nothing.** Avalonia's packages ran a build step that sent a machine identifier and
  build details to Avalonia's servers on every compile, including in this project's release pipeline. It is
  replaced with an empty step in `desktop/Directory.Build.targets`; no shipped program was affected.

### Added

- **Bitcoin: pay a Silent Payments address** (`sp1…`, BIP-352). Each payment goes to a new address that only the
  recipient can link to them. Checked against the BIP's own vectors; no payment has been made on mainnet yet.
  Receiving Silent Payments is not supported.
- **Price alerts.** Open a coin in Market and type a price; the wallet says when it is reached and keeps the alert
  marked until you dismiss it. Checked once a minute while Noro is open, on this device only.
- **Older transactions.** History can go back a page at a time for Bitcoin, Litecoin on your own server, Ethereum and
  TRON. Nothing is asked until you press the button.
- **A THORChain swap is followed in the wallet** until it is paid out or refunded, with the amounts. Before, its row said
  "confirmed" the moment the payment was sent.

### Changed

- **With Tor-only on and Tor down, a refresh ends at once** instead of waiting in each server's queue (31 s → 3 s in
  the test that measures it).
- **Swap and Market** show each coin's ticker monogram and serif amounts; the stickers are gone.
- Libraries updated: Avalonia 11.3.24, NBitcoin 10.0.26, Nethereum 7.1.0, QRCoder 1.10.0.
- **Links name the repository's new address**, `Altumptic/Noro`. The updater keeps reading the old one, which GitHub
  redirects, as installed copies do. Build attestations carry the name the repository had when each release was
  built; [docs/BUILD_VERIFY.md](docs/BUILD_VERIFY.md) says which name fits which release.
- **The guides show the wallet as it is now**: every screenshot is drawn by the app, with a demonstration wallet.
- [docs/COMPARISON.md](docs/COMPARISON.md): Noro next to Cake Wallet, Feather, Exodus, Trust Wallet, Electrum
  and Sparrow, with a measured cost of one offline password guess for each (`scripts/bench-vault-kdf.py`).
- [docs/COMPLIANCE.md](docs/COMPLIANCE.md): Ukrainian law, the EU travel rule and the European Accessibility Act.

### Fixed

- **Zcash sends work again.** Since the NU8 upgrade the network refused every ZEC transfer this wallet made
  (nothing was spent). Transfers now carry NU8's branch id. Reported by Yonkoo11 (#203).
- **The phone shows Receive in one column**, with every coin's name and network whole. It was laid out for a wide
  window and cut them to "…".
- **The phone's Market cards** are one under another, so prices are no longer cut in half.
- **The phone's quick actions have their icons back.**
- **Switching the language** rewrites the day headings in History and the "coins at zero" button at once.
- The source builds with the .NET 8 SDK that Ubuntu packages (8.0.1xx) as well as the pinned 8.0.423: three
  `Split` calls were ambiguous to the older compiler.

### Removed

- Images, animations and fonts no screen uses (about 5 MB unpacked), the old brand kit, the archive of the
  discontinued web product and two superseded plans.

## [4.10.0-beta.10] — 23 December 2026 (a GitHub pre-release) — Noro: a new name and a new look

Phobia Wallet is now **Noro**, by Altumptic. The wallet, the keys, the data folder and the way updates work are the
same; installed copies update in place. The design is written down in [docs/NORO-DESIGN.md](docs/NORO-DESIGN.md).

### Changed

- **A new look, dark by default.** One blue, graphite surfaces, **Source Serif 4** for balances and headings and
  **Inter** for everything else (both bundled, with their licences). Glints and the card shine are off by default.
  Whoever still used the old default paper theme moves to Noro once; a theme you chose stays.
- **The phone home screen**: the account chip with its short address, one big balance, four round actions
  (Receive, Send, Swap, Buy), a safety tip only while a protection is really off, and the tokens as cards.
  The bottom bar is Wallet · Collections · Swap · History · Market.
- **The desktop home screen**: a 248 px menu with the account switcher, search, the balance with its actions in one
  row, the tokens as cards, and a Market panel beside them on a wide window. Security and Discover stay under the menu.
- **The review before a transfer** shows what changes in your balance (outflows in red), the whole destination and
  the network, and a card of what Noro checked. Every line of that card comes from a check the wallet ran; it turns
  amber, with the reason, when one fails. Cancel and Confirm sit side by side.
- **Tokens are shown as their ticker on a coloured circle** on the home screens, never another project's logo.
- **The logo and the app icon** are the Noro mark (`brand/noro.svg`, with dark and indigo variants); the author
  line in the app and the files says Altumptic.

### Not changed on purpose

The Android package id, the version-code rule, the data folder, `Umbrella.Wallet.*` names, the release file names
(`PhobiaWallet-*`) and the signed checksum lists, the code-signing certificate and the repository name — installed
copies depend on them to update.

### Still to do

The browser extension is not part of this release. The send form, swap, market, asset page and settings are in the
new colours and type but keep their earlier layout; they are next.

## [4.10.0-beta.9] — 19 December 2026 (a GitHub pre-release) — a backup holds every wallet

### Changed

- **The version is the same everywhere** (Strata 1.1): the About screen, the sidebar, the file names and the
  release show `4.10.0-beta.9`, not "Beta". Copies named "Beta" are attached too, for older copies' updaters.
- **Releases are built only from a signed tag** ([keys/allowed_signers](keys/allowed_signers)).

### Fixed

- **The backup file now holds every wallet in the list.** It held the first one only, and nothing said so: a
  backup made with Beta 8 or earlier restores that one wallet. Make a new one. Restoring adds the other wallets
  and never writes over one that is there; the first wallet is selected afterwards.

## [4.10.0-beta.8] — Beta of 19 December 2026 (a GitHub pre-release) — wallet names and private settings encrypted on the device

### Security

- **Wallet names are no longer readable in the data folder.** Names, colours and coin lists in the wallet
  list, and the private settings (wallet display name, watchlist, your own servers and proxy, the key file's
  path, picture paths) are encrypted with the system's own key: DPAPI on Windows, the Android Keystore on a
  phone. There is no new password; existing files are converted at the first start. This does not protect
  against a program already running under your account, and on Linux these fields stay as they were
  (readable by your user only).
- **If you move the data folder to another computer** or reinstall the system, the wallets are all there and
  open with their passwords, but their names and those settings are blank until entered again. If a proxy was
  set, nothing is sent until you set it again.
- Security reports can be sent to security@altumptic.com, encrypted with the
  [Altumptic Security PGP key](https://altumptic.com/.well-known/pgp-key.txt).

### Fixed

- **Light theme:** amounts you hold, the confirmed badge and information text were near-white on white.
- **Phone:** coin names were cut to a few letters in the list on the home screen.

### Accessibility and policy

- Every button, switch, drop-down and field now has a name a screen reader can say; a test fails if one is
  added without it.
- [SECURITY.md](SECURITY.md) states which versions get fixes and for how long, and response targets by
  severity; [a procedure for reporting to the authorities](SECURITY/COORDINATED_DISCLOSURE.md) under the EU
  Cyber Resilience Act is written down.
- [docs/PSB.md](docs/PSB.md) has a first check against Strata 1.1, with the two points not met.

## [4.10.0-beta.7] — Beta of 10 December 2026 (a GitHub pre-release) — a new look, a key file as second factor, sync between your devices, Zcash ready for NU7

### Android: locking and backups

- **The phone app now locks** (PHB-2026-12, High). Auto-lock existed only on the desktop: on Android the
  wallet stayed open indefinitely. It now locks after the idle time, when you come back after being away
  that long, and as soon as you leave if you chose that. Until you update, lock it yourself.
- **Saving and restoring a backup, exporting the history and PSBT files work on the phone.** The buttons
  did nothing there. **If you thought you saved a backup file from the Android Beta, you did not:** make
  one after updating, and keep your recovery phrase written down.

### A new look

- Phobia in the Altumptic style: seven calm themes (the older ones are gone) and a new app icon.
- One colour throughout, the blue of the logo. Every coin icon redrawn in one flat style.
- The computer and the phone each have their own layout: two columns on a wide window; larger fields and
  full-width buttons on a phone.
- Send and Receive say how your request travels (Tor, proxy or directly) and what that lets others see.

### Two factors: a key file (encryption change)

- **Settings → Security → Two-factor** creates a small key file; keep it on a USB stick. Unlocking then
  needs the password **and** the file. The file's 32 random bytes go into the vault's key derivation
  (Argon2id's secret value), so a copied vault does not open with the password alone, even offline.
- **If you lose the file, only your 24 words restore the wallet.** Write them down first.
- Off by default. Vaults without a key file are unchanged and open as before; the file format is the same.
- A backup made while it is on needs the key file too. Switching it on or off removes a decoy wallet from
  the vault; set it up again afterwards. Older versions of the wallet cannot open a vault protected this way.

### Sync between your devices

- **Settings → Backup → Sync** saves contacts, transaction notes, servers and look into one file, and opens
  it on your other device. No server and no account: the file is encrypted so that only the same wallet can
  read it, and it contains no keys. Opening it adds what is missing and overwrites no contact or note.

### Faster unlock

- Unlocking is about a fifth faster (about 1.5 s on the test computer, from 1.85 s): the vault is opened
  while the panic password is checked, not after it. The encryption settings are unchanged.

### A warmer look

- The balance, its chart and the actions sit on one card in your accent colour, on the computer and the phone.
- Cards have soft depth; forms are centred in a wide window; Receive shows two columns when there is room.

### Your own servers, your own look

- **Test a server before you rely on it.** Settings → Privacy shows whether it answers, how fast, and
  the latest block it knows. The test goes through the same Tor or proxy as everything else.
- **Change several servers at once** with one pasted line, and copy yours to use on another device. If any
  entry is not acceptable (unencrypted, with a password in it, unknown chain), nothing changes.
- An accent colour of your choice, and on a computer an interface size from 90 to 125 percent.
- The wallet opens sooner: a much shorter intro, and none at all with animations off.
- On the phone, the open wallet is hidden from screenshots and the recent-apps preview (you can switch
  this off).

### Fixed

- NEAR history was empty: the history server changed the shape of its answer.
- A swap refused by THORChain said "Malformed quote". It now gives the reason, for example that trading
  for the pair is paused.
- Cosmos history: the archive server stopped answering searches. The wallet now asks the other servers,
  which keep only recent transactions, so **older ATOM history may be missing**.

### Zcash: ready for NU7

- **Zcash sends are now v5 transactions.** Zcash's upgrade NU7 activates at block 3,543,405, and from that
  block on the network refuses the v4 transactions this wallet built. The chain passed that height before
  2026-11-08, so the public Beta 6 cannot send ZEC now; the fix needs the next Beta. Without this change every
  ZEC send would have been refused from that block on, as after NU6.3 in July (nothing is
  ever spent by a refused send, but nothing arrives either). Sends are now v5 (ZIP-225) signed with the
  ZIP-244 digest, which every node has accepted since NU5 in 2022, and NU7's branch id is in the
  wallet. Checked against all ten of Zcash's ZIP-244 vectors, against a v5 transaction mainnet accepted
  (rebuilt byte for byte, all six signatures verified), and by a mainnet node decoding a v5 transaction
  built exactly as a send is.
- In the last few blocks before an upgrade the wallet asks you to wait rather than sign a payment
  that could not be mined under the rules it was signed for. **Install the next Beta.**
  older copies cannot send ZEC after it.

### Security

Measured against the Altumptic Product Security Baseline (class A, custody); what holds, with its proof,
and the four exceptions that remain, each with an end date: [docs/PSB.md](docs/PSB.md).

- **The duress password's decoy no longer shows the real wallet's history** (PHB-2026-11, High). The
  decoy, and a hidden wallet behind a passphrase, are the same wallet entry as the real wallet, and the
  records kept on the device were stored per entry: unlocked under duress, the decoy listed the real
  wallet's sends and transfers. History, the activity log, swaps, cached balances, watched addresses and
  found accounts are now **encrypted** (AES-256-GCM, key from HKDF-SHA256), one file per wallet and
  secret, so each wallet opens only its own.
- **Records from Beta 6 and older are deleted when you update, not carried over.** Nothing on the device
  can tell whether a plain file was the real wallet's or the decoy's (the vault is built so that nobody can
  tell whether a decoy exists), and handing it to whichever wallet you opened first could give the real
  history to the decoy. History and balances are read from the chains again; **the local activity log,
  unfinished swaps and your watched addresses start empty.** Note any swap in progress, and the addresses
  you watch, before you update. A backup from Beta 6 or older restores its wallet but not its watched
  addresses, and says so.
- **Watched addresses belong to a wallet now.** Each wallet has its own list; backups carry the encrypted
  list. A watched Bitcoin, Litecoin, Bitcoin Cash or Dogecoin address now shows its history (it showed
  none). Restoring a backup sets aside the list that was there, so the restored wallet reads only its own.
- **Updates are accepted only when the project signed them** (PHB-2026-10, Medium). Until now a download
  was kept when it matched the release's checksum list and GitHub's digest, but both came from the same
  release page as the file, so whoever could replace all three could offer an "update". Every release
  now carries `SHA256SUMS-<label>.txt.sig`, and the wallet refuses a release whose list its built-in key
  does not verify, before downloading anything, on Windows, Linux and Android. On Windows the program
  must also carry the project's Authenticode certificate; an unsigned, changed or foreign-signed file is
  deleted. Releases up to Beta 6 carry no such signature, so this version will not "update" to them.
- **Check the list yourself:** `openssl dgst -sha256 -verify phobia-release-signing.pem -signature
  SHA256SUMS-Beta.txt.sig SHA256SUMS-Beta.txt`, with the key from [keys/](keys/README.md).
- **TLS 1.2 or 1.3 only** on every connection, whatever the operating system still allows.
- **Notes, exchange keys, the address book and the explorer key** are sealed with a key from HKDF-SHA256
  and bound to their store, instead of one SHA-256. Files from before open as always and are rewritten
  the first time they are read.
- **Links are parsed before the system opens them**: only an absolute `https://` address with a host,
  and no user name, password or control characters, reaches the browser.
- **The vault, the wallet index and the address index** are written like every other file: flushed to
  disk before they replace the old one, and owner-only (`0600`) on Linux from the moment they exist.
- [docs/PSB.md](docs/PSB.md), [`.well-known/security.txt`](.well-known/security.txt), a safe-harbour
  statement for researchers in [SECURITY.md](SECURITY.md), and the release keys in [keys/](keys/README.md).

### Watch-only wallets

- **A wallet with no phrase on the machine.** Paste descriptors, `zpub` / `ypub` / `Ltub` keys or
  addresses (one a line): balances, history and fresh receive addresses, found with the same gap scan a
  phrase gets. Payments are made as unsigned PSBTs, to sign in the wallet that holds the keys, a hardware
  wallet through Sparrow or Electrum included. Every command that would sign refuses it. A bare `xpub` is
  refused rather than guessed, because watching the wrong address type shows an empty wallet that is not
  empty.
- What it watches is sealed beside its vault, under the same password; duress and panic passwords work
  as for any wallet.

### Privacy

- **Private broadcast** (Settings → Privacy, on by default). With Tor or a proxy on, a Bitcoin, Litecoin
  or Dogecoin payment is first handed to one random node of its network over a Tor circuit of its own;
  the explorers are asked afterwards only whether the network has it. The first machine to see the
  payment is no longer the server that was just asked about your addresses. Without Tor nothing changes.
- **An explorer key of your own** (Settings → Privacy): a free Etherscan key fills the history no keyless
  source serves (Fantom, Cronos, BNB Chain tokens). It ties those requests to your Etherscan account, and
  the card says so first; it is sealed per wallet and used nowhere else.

### Swaps

- **THORChain swaps work again.** Every node the wallet asked for a quote had gone — Nine Realms' host
  no longer resolves, Liquify's old host fails its TLS handshake, the cosmos.directory proxy answers 503 —
  so no THORChain quote could be had. It now asks Liquify's gateway (the node THORChain's own docs name),
  then THORWallet's public node, then cosmos.directory. A live test asks every one of them for a quote,
  so the next node to disappear is found by a test rather than by somebody trying to swap.
- **A price limit on every THORChain swap.** Quotes were taken without one, so the swap filled at
  whatever the pool gave when the deposit was seen, however far the price had moved. They are now asked
  with a 3% tolerance: a fill below it is refunded instead. The quote shows the least you will receive
  (**At least …**), for THORChain and for NEAR Intents.
- "Track this swap" pointed at Nine Realms' tracker, which is gone; it opens the swap on thorchain.net.

### Panic password and the written-down phrase

- **Panic password** (Settings → Security). Typed on the unlock screen instead of your password, it
  silently erases every wallet, note, contact and setting this app keeps on the device (only an Argon2id hash of it is stored), and the app
  opens as if freshly installed; your recovery phrase restores everything. Like the duress password, the
  wallet never says whether one is set. It is refused if it opens any wallet on the device, and no
  password chosen later can be the panic password — so it can never erase a wallet by its own unlock.
- **Check the phrase you wrote down** (Settings → Backup). Type the words from your paper: the wallet
  says whether they restore this wallet, or which word positions are wrong. The phrase is never shown,
  and what you typed is cleared once it is compared.
- Delete everything now also forgets the wallet's name, watchlist and pictures in memory; before, the
  next change to any setting wrote them back to disk. Passwords typed into the duress and panic forms
  but never submitted are cleared when the wallet locks.

### History

- **Token transfers on the EVM networks.** USDT, USDC and the other tokens Holdings shows now have their
  history on Ethereum, Optimism, Avalanche, Arbitrum One, Base and Polygon — read only for the tokens'
  own contracts, so an airdropped look-alike "USDT" never appears as a transfer. BNB Chain has no source
  that answers without a key; the Activity screen names those tokens as not read instead of looking
  empty.
- Optimism's history is asked of explorer.optimism.io directly (its old Blockscout address now only
  redirects there).

### Maintenance

- QRCoder 1.8.1, Microsoft.NET.Test.Sdk 18.11.0, and current pins of the GitHub Actions the build uses.
- Monero 0.18.5.4 bundled: 0.18.5.3 left Monero's signed `hashes.txt` (the build refuses anything not in it).
  The new sums were taken from that file after checking binaryFate's signature (81AC591F…0BDF92).
- NEAR asks FastNEAR first: the NEAR Foundation's public endpoint now answers every request with 429
  "deprecated". Staking-pool calls for NEAR are in place, but not yet on the Staking screen.

## [4.10.0-beta.6] — Beta of 15 October 2026 (a GitHub pre-release) — sending you can read, swaps followed to their end, history that is kept, notes and names

### Sending

A live test on 10 October 2026 sent a few millionths of a SOL, twice, where a few thousandths were meant.
Both transfers were real and confirmed — the amounts had been typed into the upper of **two** amount
boxes, the one that took the display currency and said so only in a grey watermark. Nothing here changes
how a transaction is built or signed; all of it changes what is on screen while that happens.

- **One amount box, with its unit written on it.** A switch beside it changes the unit (coin ⇄ your
  currency); the line under it always says the same amount the other way round, and changing the unit
  never changes the amount. Max, 25% and 50% write the coin.
- **A fee as large as the amount is its own warning**, in amber at the top of the review — it is what
  an amount in the wrong unit looks like.
- **The review opens over the page**: the amount, any warnings first, the whole address, what leaves
  and what is left, the password (Enter confirms). The fee detail, Privacy Radar and PSBT export are
  one fold away under *Details*. Coin control, the fee level, saving the address and private send are
  under *More options* on the form.
- **A receipt** replaces the line of green text that ran off the window: how it ended — *confirmed by the
  network*, *waiting for a block* or *no clear answer* — the amount, the whole address, the transaction
  id, the fee and the time; a button to copy each, the whole receipt as text, and the card **as a
  picture**. An unclear ending gets a receipt too, with the id to check before sending again.
- The receipt appears at once; balances are read again behind it instead of holding the screen for the
  better part of a minute.
- **Solana no longer gives up at one quiet server.** "Could not fetch a recent blockhash" ended a send
  while two other servers were answering. The blockhash is now asked of the listed servers in turn, the
  status is read from whichever answers, and a transaction seen nowhere after a few seconds is handed to
  the other servers as the *same signed bytes* — one signature can land once, however many carry it.
- **"Password before every send" takes the password to switch off.** Switching it on is free.
- After a send on Solana, Ethereum and the other one-address networks, the report no longer credits
  "change sent to a fresh address": there is no change there. It says what is true — one address, every
  transfer from it visible together.

### Zcash: sends signed for the upgrade in force

- **Every Zcash send has been refused by the network since late July 2026.** Zcash activated NU6.3
  ("Ironwood") at block 3,428,143. The wallet's table of network upgrades stopped at NU6.2, so it signed
  for the previous consensus branch — and a node refuses such a signature. Nothing was spent: a refused
  transaction moves nothing. But no ZEC could be sent. The table now has NU6.3 (branch id `0x37A5165B`),
  read off mainnet itself: the coinbase of block 3,428,142 is signed for NU6.2, that of block 3,428,143
  for NU6.3. Version 4 transactions, which the wallet builds, remain valid under NU6.3 (only NU7, which
  is not scheduled, drops them).
- **The check that was meant to catch this now can.** It compared the table with zcashd's source —
  deprecated, and never given NU6.3 — so it kept passing. It reads Zebra, the node Zcash runs on, and
  also asks Zebra's own consensus rule whether version 4 is accepted under the newest mainnet upgrade.

### Swaps

A live test on 10 October 2026 swapped a whole balance and got nothing back: the coins left, the row said
"confirmed", and that was all. The route had quoted one amount and been paid a smaller one — "Max" on the
Swap screen had left nothing for the payment's own network fee, so the Send screen's "Max" lowered the
amount to fit. A route holds a short payment until the quote's deadline and only then refunds it.

- **A swap is paid exactly as it was quoted, or not at all.** The amount on the payment screen is fixed;
  Max, the presets and the unit switch leave it alone, and a different amount is refused with the reason.
  Another destination makes it an ordinary send again.
- **"Max" on the Swap screen leaves what the payment's fee needs**, and a quote for more than can be paid
  is refused before any route is asked — with the largest amount that *can* be swapped.
- **A paid swap is followed to its end.** It is kept on the device and looked at every few seconds at
  first, then every half minute — after a restart and after a lock too. Its row in Activity stays
  *pending* until the other coin has been delivered and only then says *confirmed* — or *refunded*, or
  *failed*; it used to say "confirmed" the moment the payment left. The swap's own status line says
  what stage it is at, and a short payment is announced wherever you are in the wallet: how much
  arrived, how much was quoted, and when the refund starts.
- Preparing a Solana send reads the balance, the rent rule and the destination at the same time instead
  of one after another.

### Balances that keep up

- **A send is taken off the balance at once** — the amount, and the fee when it is paid in the same coin.
  It used to change nothing on screen until every chain had been read again. The figure is the last
  amount *read* less what the wallet itself has just sent; when an explorer's own reading shows the send,
  that reading stands. Money arriving meanwhile is not swallowed, and nothing below zero is shown.
- After a send only the row it came from is read again — after 5, 12, 25, 50 and 90 seconds — instead of
  the whole wallet.
- **Bitcoin and Litecoin no longer wait on a server that hangs.** Before a scan, every one of their
  servers is asked the height of the newest block — a question that names no address — and one that
  has not answered a little after the others goes to the back for a few minutes. Measured through Tor:
  the first Bitcoin server hung on two circuits in three while two others answered within two seconds,
  so the first Bitcoin balance after unlock waited fifteen seconds for nothing. A server you chose
  yourself is the only one asked, and is not probed.
- **Money arriving is seen while the Receive screen is open**: the address on it is read every fifteen
  seconds (one request, to the server its balance already comes from), with a notice and the new row in
  Activity. It used to wait for the next two-minute refresh.

### Staking

- **The yearly yield is computed, not typed in.** "~3–5%", "~6–7%" and "~15–20%" were written into the
  wallet and right on the day they were written. TRON's is now the vote reward paid per block shared among
  the votes cast; Solana's the inflation paid to stakers over the share of SOL that is staked; Cosmos
  Hub's the inflation less the community tax over what is bonded — each from the network's own figures,
  before a validator's commission, which is shown beside each validator. When the figures cannot be read
  the line shows a dash, not an old number.
- Staking TRX, SOL and ATOM was real before this and still is: positions read from the chain, validators
  listed, every action signed on the device. The other networks on that screen are information only.

### History and the balance chart

- **History for Base, Arbitrum, Linea, BNB Chain and Polygon.** No Etherscan-shaped explorer serves them
  without an API key; 3xpl does. One request a network, a thousand balance changes back, only while the
  wallet holds something there. Rows carry the amount and the direction — this source does not name the
  other side, so it is left empty rather than guessed. 3xpl refuses requests that arrive in a burst, so
  every request to it is queued a second apart and asked once more when refused. Fantom and Cronos still
  have no source that answers without a key, and the Activity screen names them.
- **Ethereum history has a second source.** When Blockscout does not answer with a list at all — down, a
  challenge page, "rate limit reached" — 3xpl is asked. An answered, empty list is still an answer.
- **Longer history everywhere.** Each source is asked for what it hands out in one request: TRON 200,
  Stellar 200, the Ethereum-family explorers, TON, XRP and Polkadot 100, Cosmos and BlockCypher 50. They
  were 25–30. No extra requests, and no more addresses told to anybody.

- **History is kept, and grows.** Each wallet's on-chain history is saved on the device and added to at
  every read. An explorer that answers nothing today no longer makes last month disappear, and sources
  that list a page at a time reach further back with every read. Clearing the history (Settings) and
  "Delete everything" remove it.
- **Solana history** was the twelve newest transactions from a single server, with nobody named on the
  other side. It now tries the listed servers in turn, goes two hundred signatures back, fetches only
  what it has not read before, and names the sender or the recipient.
- **A transfer belongs to the wallet that made it.** With several wallets, a send from one was listed in
  all the others — including the one that received it. A "pending" row is marked confirmed once an
  explorer lists its transaction, and rows keep their place in time after a restart.
- **The balance chart is drawn through your transfers.** It was "today's holdings at past prices": a
  wallet funded an hour ago showed a day of balance it never had. Each coin's amount is now worked back
  through the transfers the wallet has read, so a deposit is a step up at the moment it arrived. Where
  no transfer falls in the window the line is what it was, and the note under the chart says which kind
  it is. The cliff at the right-hand edge — the last point taken from another price source than the
  rest — is gone.
- The Activity list draws a page at a time ("show more" for the rest; the CSV export has all of it): a
  long history rebuilt on every recorded event is what made the wallet stall after a failed send.

### Notes, names and the addresses you know

- **"First send to this address" was said about addresses paid the day before — every time.** The wallet
  kept the other side of a transfer only as `abcd…wxyz`, which equals no address and resembles none: it
  could not recognise an address it had paid, and — worse — it could not notice a **look-alike** of one
  from history (only the address book and your own addresses were compared). Transfers now keep the whole
  address. An address you have paid reads "you have sent to this address before"; a twin of it is flagged
  in red; an address that only ever paid *you* is still a first payment — that is exactly how a poisoner
  gets into a history. The notice also waits until this wallet's history has been read.
- **A note for yourself on any transfer** — on the Send form, on the receipt, or later in Activity — kept
  encrypted on the device against the transaction and never sent. A transfer the wallet has just made can
  be written on at once; it used to need an explorer to list it first.
- **Names for addresses.** The editor under a transfer has a second line: a name for the address on its
  other side, kept in your encrypted address book. Every transfer to or from that address then shows the
  name, and the Send screen knows it.
- The editor opens **under the row** it belongs to. It used to open at the top of the page, out of sight
  of the transaction it was for.
- Swap: the flip button has a row of its own between the two panels — it lay on top of the balance and
  its "Max" button.

### Balances

- A balance nobody answered for is asked again by itself after 4, 10 and 25 seconds, instead of standing
  as "could not be read" until the next full refresh two minutes later.

### Looks

- Swap and Send: coin logos in the pickers, both Swap pickers on one line and one width, a card that
  keeps its width when the introductory note is closed. The Tor rows of Activity carry an onion.
- **On a phone** (every screen rendered at 390 px and checked): the Market list showed a logo and a dash
  per coin — its price, change, sparkline and "this wallet" columns took 506 pixels of every row, the
  coin's name none; on a narrow screen the sparkline and "this wallet" go and the name is back, and the
  chart window moves under the title instead of over its status line. Swap's "From (you pay)" and "To
  (you receive)" were cut off and ran into the wallet's name. Security's two buttons were wider than
  the screen, the second one cut at its edge and the score squeezed out; they now wrap under the score.
  Send's address label ran off the right edge. Activity showed a transfer as an arrow, an amount and a pill —
  five columns left the title none and pushed the time off the screen; on a phone the status, note button
  and time now take a second line under the title, and long titles wrap. In Settings → Wallets the
  second and third wallets showed no name and a cut Remove button: the buttons now go under the name. The
  note editor's labels and an unclear receipt's status line wrap instead of running off the card.
- **Every Settings tab can be reached on a phone.** The tab row ran past the screen with no way to scroll
  it: Backup and keys, Guide and Danger zone were out of reach on Android. The tabs wrap now, and so do an
  asset's actions and a staking position's four buttons. On the review sheet the confirm button read "Підтвердити й
  надіс." beside Cancel; on a phone the two now stand one under the other.
- **Buy crypto and P2P & DEX in your language.** The 25 providers' kind, badge and description were in
  English whatever the language; they follow it now, a language switch included. On a phone the three
  "How it works" steps stand one under another instead of three cut columns, the two buttons wrap, and
  a provider's name, kind and badge wrap instead of running off the screen; the in-wallet swap's button
  goes under its text.
- Prose with a maximum width was centred on a wide window rather than starting at the left edge — a
  provider's description sat off to the right of its name. Ten such blocks (Buy, P2P, Activity, NFT,
  Settings) start at the left now. The Buy and P2P tiles of Explore wrap instead of being cut.
- **A send that fails says why in your language.** The senders' messages were English whatever the
  language. The ones people meet — a wrong or own address, the amount, too little money, a network that
  did not answer, an account not yet activated, a minimum transfer — are translated whole in all six
  languages, with the server, figure or transaction id they carry. The rare, technical rest read a
  sentence in your language saying what kind of trouble it is ("The network did not answer as expected",
  "The transaction could not be made — nothing was sent"), with the original line under it. A test reads
  the senders, so a new message nothing can place fails the build. The sixteen messages that say a send
  may have landed and must be checked before sending again — the ones that prevent paying twice — are
  translated whole, with the block, ledger or transaction id they name. When no swap route gives a quote,
  a line in your language says so above what each route answered, and a swap's deposit that cannot be
  built says why the same way a send does; so does a staking action that fails.
- **News reads in your language.** Forty of its forty-four notes were English in every language and
  described a wallet that no longer exists (Umbrella 2.x, the paused web version). The page keeps the
  current notes — all translated, the rename to Phobia included — and links the full history in the
  CHANGELOG. A language switch redraws them.
- The connection chip above the lock button says **NETWORK BLOCKED**, not "BLOCKED" — beside a padlock
  it read as "the wallet is locked".
- Staking: the note no longer calls the rates "typical, approximate" — they are computed from each
  network's own figures — and a yield not read yet shows a dash, not an empty space.

### Bundled Tor and libraries

- **Tor 15.0.25** (Tor 0.4.9.14) on Windows, Linux and Android. 15.0.24 was pruned from the Tor
  Project's mirror, which stopped the supply-chain check. Every hash is the one in Tor's signed sums
  file for 15.0.25, its signature checked against the pinned Tor Browser Developers key.
- NBitcoin 10.0.16 and NBitcoin.Altcoins 6.0.10 — patch releases of the library behind Bitcoin-family
  signing; every signing test vector still passes. The test runner moves to xunit.runner.visualstudio 4.

### Repository, security checks and documentation

Nothing in this part changes what the wallet does with your coins; it changes what can be checked about it.

#### Security

- **Linux: the data folder and every file in it are now readable by you alone.** A self-review found
  them created with the system default (folder `0755`, files `0644`), so another account on the same
  machine could read the plain-text ones — address book, watched addresses, activity log. The vault was
  encrypted all along. The folder is now `0700` and every file the wallet writes `0600` from the moment
  it exists, not tightened afterwards; tests pin both. Android's app storage was already private, and so
  is Windows' `%APPDATA%` — a portable copy on another drive inherits that drive's permissions.
- The self-review itself — secrets in logs, wiping keys from memory, files at rest, local services — is
  in [docs/SECURITY_REVIEW.md](docs/SECURITY_REVIEW.md), with what is still open.

#### Checks

- **Semgrep** (C#, secrets, GitHub Actions rules) runs beside CodeQL on every pull request; CodeQL now
  also reads the workflows themselves.
- **Every NuGet package is pinned by hash** (`packages.lock.json`) and CI restores in locked mode: a
  package that changes on the feed fails the build instead of shipping.
- Workflows hold write access only in the jobs that publish; the release page gets each release's
  signed **provenance** file, so an attestation can be checked offline.
- **Coverage** of the offline suite is published weekly and on every push to `main`.

#### Repository

- A shorter README — what it is in five seconds, then the features, screenshots, architecture and a
  Results table of what was measured — with the full tour moved to [docs/FEATURES.md](docs/FEATURES.md).
- [docs/testing.md](docs/testing.md) describes every test layer and what a failure in it would mean;
  [docs/architecture.md](docs/architecture.md) gains the send path as a diagram and the repository layout.
- CONTRIBUTING rewritten around `good first issue` / `help wanted` and area labels.

## [4.10.0-beta.5] — Beta of 9 October 2026 (a GitHub pre-release) — Decred sends, ATOM and DOT history, live checks that mean something

### Decred sends

- **DCR can be sent**, from the wallet's Ds… address (the BIP44 account Trust Wallet, Ledger and Exodus
  use). Decred is not Bitcoin with another hash: its transaction has a prefix and a witness, its id is
  BLAKE-256 of the prefix, and every input repeats the amount, block height and position-in-block of the
  coin it spends — dcrd refuses an input whose "fraud proof" disagrees with its own record.
- Written from dcrd's `wire` and `txscript` sources and **checked against mainnet**: the signatures of two
  real transactions — one input, and nine — verify against the signature hashes this code computes, and
  the bytes read back exactly. A payment from a real coin, signed with a stranger's key and broadcast,
  was refused by mainnet at the signature check and nowhere earlier: the format, the coin, the fraud
  proof and the fee were all what the network expects.
- Each chosen coin's height and position are read from the transaction that created it, which must also
  confirm the coin pays this address that amount — an explorer that contradicts itself is not signed
  for. Coins from staking transactions are not spent this way. Fee 0.00015 DCR per kB (about 0.00004
  for one coin), dust and change handled as dcrd does; the review shows the exact fee.
- **Decred's servers:** the Decred project's dcrdata hung for 21 seconds per address lookup on
  2026-10-08 while a community instance of the same software, **Bison Explorer**, answered in 0.3 —
  it now stands behind dcrdata for balance, history, coins and broadcast. A server you chose stays the
  only one asked.

### History for Cosmos Hub, Polkadot and three more EVM networks

- **ATOM history** from **CryptoCrew's Cosmos Hub archive node**, whose transaction index runs from the
  chain's start. It stayed off until now because ordinary public servers prune that index — one answer
  in nine for an account with known sends — and an empty list that means "pruned" is worse than none.
  Sends, receipts, multi-send payouts and IBC transfers out. Mass "airdrops" of a micro-ATOM to
  thousands of look-alike addresses, with a memo advertising a "claim" site (address poisoning), are
  left out; a single small transfer to you still shows.
- **DOT history** of transfers on Asset Hub and the relay chain, from **Statescan** (OpenSquare) — Subscan
  now refuses requests without an API key. Your own sends link by the hash they were submitted under, so
  a payment made in the wallet is one row.
- **History on Optimism, zkSync Era and Avalanche**, read only while the wallet holds something there, so each indexer learns the address only for a network it is used on (Blockscout; Routescan for Avalanche). Base, Arbitrum, Polygon, BNB, Linea, Fantom and Cronos have no history source left that answers without an API key — Blockscout's instances for them answer with a Cloudflare challenge — so there the wallet shows its own sends only, and says so.
- All of these are on Settings → Privacy, contacted only to read history.

### Faster when a server hangs

- Balance reads for XRP, Stellar, NEAR, Nano, Decred, Cosmos, Polkadot and Solana tokens give each
  server 8 seconds (15 over Tor) before asking the next, as Bitcoin-family reads already did.

### Monero and Android

- **One Monero node replaced:** node.sethforprivacy.com stopped answering; Stack Wallet's public node
  (monero.stackwallet.com) takes its place in the list.
- **The Android self-test starts the Monero service too** when the APK carries it for the device: through Tor,
  behind its login, restoring a throwaway wallet and waiting for a node's chain height. The emulator check
  cannot run it — Monero publishes no x86_64 Android build, and the ARM64 APK on an x86_64 image that
  translates ARM was tried and fails before our code runs (Google's translator stops the .NET runtime with
  SIGILL) — so Monero on Android is still proven only on a real phone.

### Checks that mean something

- **Live tests ran into each other.** Each class that reaches the internet lifted the suite's offline
  wall for itself and one of them put it back when it finished — while the others were mid-request. A
  live run reported 24 failures, GitHub, XRP, Solana and Polkadot "down" among them; run one at a time,
  40 of 43 passed, and the three left were real (dcrdata slow, the dead Monero node). They now run as one
  collection, one at a time, and a test fails if a live class is left out of it.

### Windows code signing

- [docs/CODE_SIGNING.md](docs/CODE_SIGNING.md): the routes from the self-signed certificate to one a
  certificate authority vouches for (SignPath Foundation, free for open-source projects, is the fit;
  Azure's is for individuals in the US and Canada only), and what the pipeline changes then. Applying is
  the maintainer's step.

## [4.10.0-beta.4] — Beta of 8 October 2026 (a GitHub pre-release) — balances several times faster, Litecoin answers again, betas without numbers

### Betas have no numbers

- The wallet, its update strip, the installer and the release files say **Beta**:
  `PhobiaWallet-Setup-Beta.exe`, `PhobiaWallet-Beta-win-x64-portable.exe`,
  `PhobiaWallet-Beta-linux-x64.tar.gz`, `PhobiaWallet-Beta-android.apk` and `SHA256SUMS-Beta.txt`. Two
  betas are told apart by their date: "Phobia Beta · 8 Oct 2026 is available — you have Phobia Beta". Each
  release still has its own tag (`v4.10.0-beta.4`), because a published tag is never moved, and Android
  needs its version code to rise.
- Copies from before this one look for numbered names, so every beta also carries the same files as
  `…-Beta-4…` with a `SHA256SUMS-Beta-4.txt` of their own, attested like the rest: their one-click update
  keeps working. `scripts/verify-published-release.sh` checks every checksum list on a release page.

### Faster

- **Balances arrive several times sooner.** A public explorer that hangs used to hold each lookup for up to
  20 seconds before the next server was tried; an attempt now gets 8 seconds (15 over Tor). The receive
  and change branches of a Bitcoin-family wallet are scanned side by side, sharing one limit of eight
  requests per chain, so no server sees more at once than before and the set of addresses asked about is
  the same. Measured on a restored wallet over the public servers: a first refresh that took 48–131 s took
  about 17 s.
- **Unlocking and refreshing derive less.** The account key of each coin (m/purpose'/coin'/0') is derived
  once per session instead of once per address; it is forgotten when the wallet locks.
- **The window opens sooner.** Its fifteen pages used to be built before it appeared — Settings alone
  116 ms on a cold start — and every hidden page kept answering every change. Each page is now built the
  first time it is opened, and kept. Measured cold: the window is built in 0.43 s instead of 0.9–1.3 s.

### Litecoin and Bitcoin

- **Litecoin answers again.** It had one server, litecoinspace, for its balance, fee, broadcast and
  history, and in October 2026 that server stopped answering address lookups (Cloudflare 522/502 after
  20 s each): every Litecoin balance read "unknown". Litecoin now has Dogecoin's arrangement — Bitcore and
  BlockCypher beside litecoinspace, the healthiest first; fee and broadcast through BlockCypher; history
  from BlockCypher, netted per transaction, with links to its explorer.
- **Bitcoin has a server of a different kind behind its Esplora instances**: Bitcore, for the balance,
  the fee estimate and the broadcast. A broadcast tries each Esplora instance in turn, then Bitcore.
- A server you chose in Settings is still the only one asked, for both. Settings → Privacy lists Bitcore
  and BlockCypher for Litecoin.

### Clean-up

- The Android project no longer lists Tor and Monero's libraries a second time (the SDK packs them by
  their folder), which only produced "already contains" warnings; a compiler warning in the market code is
  gone.

## [4.10.0-beta.3] — Beta 3 (a GitHub pre-release) — the phone gets its own Tor and Monero; signed, attested builds with an SBOM; privacy fixes from the readiness audit

> **Beta 2 (v4.10.0-beta.2) was tagged from the same code but its release build stopped at the APK
> signature check**, which looked for an older `apksigner` wording and so read no fingerprint from a
> correctly signed APK. It has no Android file and no checksum list, so no wallet installs it; Beta 3 is
> that release, complete, with the check fixed. Tags are never moved, so it is a new number.

A readiness audit of Beta 1 (2026-10-07): the network privacy the wallet claimed, checked on the wire,
and the places it was not true fixed.

### Android

- **The phone has its own Tor.** The APK carries the Tor Project's own Android build of Tor (checked
  against their signed sums, like the desktop's) and runs it the way Tor Browser for Android does, from the
  app's native-library folder. Settings → Privacy → Tor works as on the desktop: the same kill-switch, the
  same circuit per purpose. Android may stop Tor while the app is in the background; it starts again when
  you come back, and nothing goes out directly in between. Orbot still works instead.
- **Monero on the phone.** The APK carries the Monero project's Android `monero-wallet-rpc` too (checked
  against binaryFate's signed `hashes.txt`), so XMR shows its balance and sends on the phone, with the same
  random login as on the desktop.
- **The phone looks for updates.** When a newer release is out, a strip on Home says so and *Download*
  opens that release's APK; Android installs it, only over a copy signed with the same key.
- A CI job installs the APK on an Android emulator and proves it starts, draws its first screen and that
  its Tor bootstraps; another runs the Linux build on a virtual display and asks check.torproject.org
  through its Tor. Screenshots are kept with each run.

### Linux

- **Tor on Linux starts.** The Tor Project's Linux Tor needs its own libevent and OpenSSL, which ship
  beside it in their bundle; the tarball carried Tor without them, so on any system lacking exactly those
  libraries Tor exited at once ("Tor failed"; with Tor-only on, the wallet then refused every request
  rather than going direct). The libraries ship now, Tor is started with them, the build proves the staged
  Tor runs, and a CI job runs the Linux build and asks check.torproject.org through its Tor.

### Updates

- **Linux installs its update with one click**, like Windows: the verified tarball is unpacked over the
  program's folder (each file renamed into place; the data folder is not touched) and the new version
  starts. It used to stop at "unpack it over this folder yourself".

### Security and privacy

- **Tor circuits are really separated now.** Address lookups, broadcasts, prices, swaps and the rest were
  meant to reach Tor under different SOCKS usernames, so that the exit that saw your address is not the
  one that sees you spend from it. The label was written where .NET's SOCKS client never reads it, so every
  request arrived with no username and shared one circuit. A test now runs a SOCKS5 server on loopback and
  reads the username off the handshake. (A circuit per server as well was tried and measured: Tor could not
  build thirty at once quickly enough to finish the Bitcoin-family balance scans, so it is per purpose.)
- **The local Monero service has a login.** It ran with `--disable-rpc-login` on a fixed loopback port:
  anything that could reach it — a web page included, through a cross-site POST the browser sends without
  asking — could have told the open wallet to send. It now makes a random login that only your account can
  read, and the wallet answers its Digest challenge. A copy of the service left behind by a crash is ended
  first, and a port taken by something else is refused rather than handed the wallet's keys.
- **A custom proxy never resolves names on this machine.** `socks4://` (which makes .NET look every server
  up in your own DNS first) is used as SOCKS4a; `socks5h://`, the spelling curl and Tor's docs use, is
  accepted (it used to fail every request).
- **Android with Orbot keeps its kill-switch.** The phone switched Tor-only off at every start — even with
  Orbot set as the proxy, the one setup it protects — and disarmed it only after arming the transport, so
  that session refused every request while the switch read "off". The status line now says "through your
  proxy". [How to set up Orbot](docs/guides/android.md#or-through-orbot).
- **A token is priced on its contract, not its name.** A token calling itself "USDT" (or ETH, TRX, BTC)
  from any other contract was counted at the real coin's price; it is now worth nothing and folded away
  with the spam.
- **Every wallet asks for the same price list.** The list used to include the tokens you hold — and a
  Monero-only request when you held Monero — so the price service could tell wallets apart by what they
  asked for. Now it is one fixed list, one shared request, reused for 20 seconds.
- **The balance chart no longer names your coins.** To draw the Home chart the wallet asked the price
  service for the history of exactly the coins held. It now asks for the whole market list, in the same
  order from every wallet, and draws as soon as the coins it needs have arrived (at once from what is
  already on the device). Settings → Privacy now also says that KuCoin, a chart fallback, learns which
  coin a chart you open is for.

### Market, currency and balances

- **The Home market card shows coins, not code.** It printed `MarketRowViewModel { Symbol = BTC… }`: its
  row layout was defined on the Market page only. A test now draws every screen, desktop and phone, and
  fails on any such text.
- **Figures are always in the currency they are labelled with.** A rate that failed to load was taken as
  1.0 and never asked for again, so dollar figures stood under ¥ or ₴. Rates are kept on disk and applied
  together with the symbol; without a rate, figures stay in dollars and say USD. The chart's axis, candles,
  crosshair and caption follow the chosen currency, and the fiat field in Send and Receive now takes that
  currency (it took dollars: "100" beside yuan figures meant $100).
- **Balances appear as each chain answers**, a price missing from one answer no longer zeroes a holding,
  and the 24-hour change is exact.
- **Settings, balances, address book, activity, market data, the watch list and a vault restore are
  written atomically**, so a crash or power cut mid-save leaves the previous copy, never half a file.

### Release integrity

- **Windows executables and the installer are signed** (Authenticode, SHA-256, RFC 3161 timestamp) by the
  author's key, and **the APK is signed with one stable key** from now on. Fingerprints in
  [SECURITY.md](SECURITY.md#verifying-what-you-run). The Windows certificate is self-signed for now.
  Beta 1's APK had a key of its own, so moving from it to Beta 3 on Android takes one reinstall (back up
  the 24 words first).
- **Each release carries an SBOM** (`PhobiaWallet-<label>-sbom.spdx.json`), covered by the sums file and
  the build attestation.
- **Release tags are immutable.** The `v*` tags moved on 2026-10-03 are back on the commits they were
  built from, and a repository ruleset now forbids moving or deleting a release tag. The release workflow
  refuses to build into a release that already has files.
- **Every GitHub Action is pinned to a commit**, and an OpenSSF Scorecard of the repository is published
  every week.
- **Bundled Monero is 0.18.5.3** (0.18.5.1 was withdrawn from the signed hash list).
- **Screens are tested as drawn.** A new test project renders every section, desktop and phone, with the
  real styles, and fails if any of them shows an object's name instead of words.

### Swap

- **Every coin that swaps offers "Swap" on its page again**, opening the swap with that coin already chosen
  (for Decred, which this wallet cannot send yet, as the coin to buy). Thirteen chains had the button hidden
  because the chain list still said they could not swap.
- **Polkadot is no longer offered**, and TON goes through NEAR Intents only: checked live, the Exolix
  exchange lists neither on its own network, so those pairs could only ever fail.

### Documentation

- `docs/TOR.md` described the deleted web server; it now describes the wallet's Tor, kill-switch, circuits,
  custom proxy, Orbot and Monero routing. README, threat model, privacy page, roadmap and pre-beta checklist
  brought up to date (chains, themes and test counts, Android, the swap routes, what still is not done).
- [BUILD_VERIFY.md](docs/BUILD_VERIFY.md) rewritten: checksum, signature, attestation and building it
  yourself, with exact commands and what is and is not bit-for-bit reproducible. Security policy,
  vulnerability history (the issues above, found by our own review), audit status, privacy pages, Tor,
  architecture and the in-app guide's technology section updated to match.

## [4.10.0-beta.1] — Beta 1 (a GitHub pre-release; installed beta copies update to newer betas by themselves) — Umbrella is now Phobia; Monero seeds in every language

Published as a **beta**: a GitHub pre-release. A 4.9.0 copy does not update to it by itself (download it
from the release page); a beta copy updates to newer betas, and then to the full release, by itself.

### Phobia on Android

- **An Android app (APK, Android 7.0 or newer, 64- and 32-bit ARM).** The same wallet — the same keys,
  signing code, coins and pages — laid out for a phone: the balance card with the 24-hour move in percent
  and in money and a note when there is unread activity; the portfolio chart (1D / 1W / 1M / 1Y, follows
  your finger); Receive, Send, Swap and Buy tiles; your assets with their 7-day lines and network chips;
  a four-coin market overview; and a bottom bar with Home, Activity, Explore, Settings and the crystal
  button for quick actions. The wallet's name opens the wallet switcher; the phone's back gesture closes
  a sheet, then returns home. Guide: [docs/guides/android.md](docs/guides/android.md).
- **Seed and Monero key screens are FLAG_SECURE** on the phone — no screenshots, no recording, a blank
  recent-apps preview — as the desktop blocks capture of the same screens. Android backup is off, so the
  vault never goes to a cloud backup. The only permission is the network.
- **On a phone the wallet says "this device"** where the desktop says "this PC", in every language.
- **Not on the phone yet:** Tor and the Monero wallet service (bundled with Windows and Linux only), so the
  phone reads each chain directly and Settings says the servers see its IP; no automatic updates.
- **New theme: Ice** (Phobia blue) — the phone's default, and in Settings on the desktop too.
- The release attaches `PhobiaWallet-Beta-1-android.apk`, in the checksum manifest and the build
  attestation like every other file; CI builds the APK on every change.
- Under the hood: every page is its own file (`Views/Pages/*`), so the desktop window and the phone shell
  host the same pages; onboarding moved out of the main window the same way.

### Swap any coin for any coin

- **Every coin the wallet holds can be swapped for every coin it can receive**, each on its own network:
  Bitcoin, Litecoin, Dogecoin, Bitcoin Cash, Zcash, Ethereum and its networks (Arbitrum, Base, Optimism,
  BSC, Avalanche, Polygon), TRON and its USDT, Solana, XRP, Cardano, Stellar, TON, Cosmos Hub, Monero,
  Nano and Decred. The pickers show the coin and its network ("USDT · TRON"), and only what the open wallet
  can pay with or receive at.
- **Three routes, chosen by trust, and named before anything is paid.** THORChain first — nobody holds the
  coins. Then NEAR Intents (the 1Click API): the coins go to a one-time deposit address, a smart contract
  fills the swap and refunds the payer if it cannot; without a partner key it adds a 0.25% fee, and the
  quote says so. Then Exolix, an exchange that holds the coins for the minutes of the swap — the only route
  for Monero, Nano and Decred, shown in a warning colour. When one route cannot quote a pair, the next is
  asked, and when none can, each one's own reason is shown.
- **One review for every payment.** THORChain deposits from BTC, LTC, DOGE, BCH and ETH are signed in the
  swap screen as before. Every other route opens its payment on the Send screen, filled in — coin, deposit
  address, amount, memo — under a banner that says what it buys and through whom, for the same review and
  password as any send. Once paid, the swap is followed until it is done, refunded or failed.
- NEAR Intents and Exolix are in the network counterparty list: both are told the paying and the receiving
  address.

### Nano sends

- **XNO can be sent.** A send first pockets the received payments it needs (Nano only spends what the
  account's own chain has received), then publishes a state send block. There is no fee: each block carries
  a few seconds of proof of work computed on this computer — an unrolled BLAKE2b-64 made it about ten times
  faster, so a send's work takes seconds, not a minute and a half. The block hash is pinned to a real mainnet
  block, the signature byte for byte to the Nano documentation's signed block, and a live node accepts the
  signature and the work (a block with one signature bit flipped is refused as "Bad signature").

### Faster

- **Charts open drawn.** The market list's sparklines, a coin's chart and the balance chart used to fetch the
  same candles three times; they now share them, and identical requests in flight are made once. A coin's
  chart draws from the candles already in hand (in ~0.15 s) and only fetches when they are old; the last
  session's candles are kept with the prices, so the sparklines draw before the network answers.
- **The balance chart** reads only the coins held, four at a time — it used to walk every listed coin one
  after another.
- **Switching theme** builds the theme off to the side and swaps it in whole: ~0.06 s instead of ~0.6 s of a
  frozen window.
- **Back in the window, the balance is read again** when it is older than half a minute, instead of waiting up
  to two minutes for the next timer tick.

### Staking from the wallet

- **Stake TRX, SOL and ATOM — real transactions, signed here.** TRON (Stake 2.0): freeze TRX for energy and
  give all its votes to a Super Representative picked from the elected 27, claim the voting rewards (once a
  day), unfreeze (14 days) and withdraw. Solana: a stake account created at a seed of the wallet's own key
  ("phobia-stake-N", so the one key creates, finds and controls it — no second keypair), delegated to a
  validator from the live vote accounts; undelegate and withdraw per account, reserve included. Cosmos Hub:
  delegate to an active validator (commission shown), claim every delegation's rewards in one transaction,
  undelegate (21 days). Every action is reviewed in words, confirmed with the password like a send, shown
  in Activity, and read back from the chain afterwards.
- **Nothing TronGrid builds is signed blind.** TronGrid builds each TRON staking transaction; the wallet
  decodes the protobuf it returned and refuses to sign unless it is exactly one contract of the expected
  type, from this wallet, for the amount, resource and Super Representative asked — and the id signed is
  the SHA-256 of those bytes. Pinned to real transactions TronGrid built; a whole Solana stake transaction
  passed a validator's simulation, and delegate / claim / undelegate passed the Hub's simulation.
- TronGrid's free tier allows three requests a second; a stake is two transactions back to back, so a
  refusal for the rate is waited out and asked again.
- Ethereum, Cardano, TON and Polygon stay described, with how staking works there.

### Connect, rebuilt

- Watched addresses and exchange accounts are listed the way the wallet lists money: each with its coin or
  exchange badge, what it holds now and its value, the counts and the total at the top, Addresses and
  Exchanges on their own tabs, and exchanges picked from tiles. The explanation is a note that closes.

### Faster

- **Unlocking no longer waits for the network.** The first balance refresh ran inside the unlock's busy
  state, so the wallet opened only when every server had answered. It now opens at once with the last saved
  balances and fills in.
- **A background refresh no longer blocks anything.** The minute-by-minute refresh set the same busy flag
  the user's own actions wait on: for the 5–60 seconds it took over Tor, Send, Confirm and a dozen Settings
  buttons were grey, and Swap showed "updating prices and balances" instead of a quote. It has its own flag now.
- **The vault's two slots are opened side by side** — the same work whatever the password, half the wait —
  and every chain's address is derived in parallel.
- **Startup:** the intro screen held the window back for two seconds; now about half a second. While the
  lock screen waits, the key derivation and the address code are compiled once on a throwaway input, so the
  first unlock runs warm, and published builds ship ahead-of-time compiled code (ReadyToRun).

### Smaller things

- Activity's explanation is a note that closes, like Swap's and Buy's.
- Swap: the wallet's name, the balance, the amount and the coin picker each have their own place — the
  wallet name used to run under the picker — and the flip button sits in the gap between the two panels.
- P2P & DEX: the "In the wallet" badge's text is centred.
- **The official Telegram channel is now [t.me/PhobiaStat](https://t.me/PhobiaStat)**, everywhere the wallet,
  the installer and the documents name it.

### Easier to use

- **The balance chart follows the pointer.** Each point says what the coins held now were worth at that
  moment, when it was, and how far the worth had moved since the start of the window; the last point is the
  balance above it, at the live price. A wallet of stablecoins used to draw as a mountain range — the scale
  stretched a 0.05% wobble to the full height — and now draws as the near-flat line it is (the scale never
  stands for less than 1% of the value). A range switch draws at once from the prices already on the device,
  then again when the network answers.
- **Settings search finds things.** It searched seventeen English phrases, so "тема" or "мова" found
  nothing. It now searches what every Settings card says — titles, hints, switches — in the wallet's language
  and in English, plus words people type that the screen does not (seed, proxy, тема…), and a result opens its
  pane and scrolls to the card, which lights up for a moment. A test keeps the index in step with the screen.
- **"Back to top".** A round button fades and rises in at the bottom right once a page is scrolled well past
  its first screen, and glides back up on a click. Settings → Appearance → Interface turns it off.
- **Notes that close.** Swap's note on how routes are chosen and Buy crypto's "How it works" card each have
  a ✕ and stay closed; Settings → Appearance → Interface brings closed notes back. Swap no longer lists every
  coin it can swap — the pickers are that list.

### A wallet's figures stay that wallet's

- **The total is the whole wallet.** With a network picked above the asset list ("Bitcoin"), the next
  refresh turned the total into that network's figure, and the wallet switcher showed it as the wallet's
  balance. The total now always counts every holding; the filter only narrows the list.
- **A switch no longer shows the previous wallet's figure under the new name.** The switcher read the rows
  on screen for the open wallet even while they were still the previous wallet's, or the locked
  placeholders ("$0.00"); it now reads them only once they are the open wallet's own, and its last saved
  balances until then. Balances are saved only under the wallet they were read for.
- A wallet the app named itself ("Wallet 2") reads in the wallet's language ("Гаманець 2"), like "Main wallet".

### A removed wallet can be brought back

- **"Remove" no longer erases a wallet.** One press deleted a wallet's encrypted vault — its only copy of the
  seed on this device — with no question asked. Now the first press turns the button into "Confirm removal"
  for six seconds, and the second only takes the wallet out of the list: its vault moves to **Removed
  wallets** (Settings → Wallets), where "Restore" puts it back, opening with its own password as before.
  Only a full data wipe deletes a removed wallet's vault.

### Wallets, Market and history

- **Switching wallets no longer stops working after the first switch.** The switch ended with the new
  wallet's balance refresh, and while a command runs its buttons are disabled — every Switch button in
  the app stayed grey for as long as that refresh took, over Tor a minute or more.
- **"Every wallet's balance" works.** The figures were only in the switcher's pop-up, and a wallet the
  wallet had never read showed $0. Each wallet now shows its balance in Settings → Wallets too, with the
  total of all of them; a wallet that is not open is read in the background — at the addresses it
  remembered, or, for one never opened on this device, at addresses derived with the password in use
  (the phrase is dropped again straight away). A wallet not read yet shows "—", never a made-up zero.
- **Market lists blockchains and tokens apart.** Bitcoin, Ethereum, Solana, TON, BNB Chain, Polygon… are
  networks with their own coin; USDT, USDC, Chainlink and Uniswap are tokens — contracts that live on one.
  Each token says which networks carry it, and every EVM network says it shares the 0x address. The
  price, change and holding columns now line up whatever the length of a coin's network line.
- **History for Dogecoin, Zcash, Nano and Decred**, each from the server its balance already comes from:
  BlockCypher across Dogecoin's used addresses, Blockchair then 3xpl for Zcash, the Nano node, dcrdata.
  A Dogecoin or Decred payment with change shows what actually left the wallet, not the whole input.
- **History loads all coins at once.** One after another, the list waited for every explorer's
  round-trip in turn; now it waits for the slowest one.
- **The Linux build carries Tor again.** Its script still fetched Tor 14.5.7, which the Tor Project
  had since removed, so the download failed and the tarball shipped without Tor, with only a warning in
  the build log. It now fetches 15.0.24, the version the Windows build uses. Both Tor and Monero are
  checked against SHA-256 hashes pinned in the script, read from each project's signed sums file
  (signatures checked against the keys the Windows scripts pin), and a release stops rather than ship
  without either.

### The wallet reads its coins again — on Tor and off it

- **"Tor only" no longer cuts the wallet off after a restart.** The setting was remembered but Tor itself
  was not: on the next launch every request was blocked, waiting for a Tor that nothing started, and every
  balance read "unknown". Turning Tor on is now remembered, and a Tor-only wallet starts Tor on launch.
- **A Tor left behind no longer stops Tor from starting.** The wallet's Tor always uses the same port
  and folder, so a Tor that outlived its wallet (a crash, a forced close, an update) made every new start
  fail with "Tor exited before it finished bootstrapping". The wallet now ends a leftover copy of its own
  Tor before starting one — never a Tor Browser or system Tor — and Tor itself now exits within seconds
  of the wallet going away. When Tor does stop early, the message gives Tor's own reason.
- **The connection chip says what is happening**: "Connecting…" while Tor starts, and "No route" when the
  IP mode is pinned to IPv6 (or IPv4) on a computer that has none — with a warning under that setting.
- **Bitcoin answers in seconds again.** It reads from mempool.space, then mempool.ninja, then Blockstream,
  which had been answering "too many requests" for whole sessions (mempool.emzy.de stopped answering and
  was dropped). A server that refuses is now asked last, for five minutes, by every coin that uses it —
  before, each of a scan's addresses waited on it first, and a new wallet's Bitcoin scan took four minutes.
- **Prices when Binance refuses** (it turns away many Tor exits): KuCoin, then CoinGecko, then Bybit for
  whatever is still missing. A Tor-only wallet priced two coins out of twenty-seven.
- **Ethereum and five EVM networks had lost their servers.** Cloudflare's Ethereum gateway answers
  "Internal error" to every balance read, and Ankr — the fallback for Ethereum, BSC, Polygon, Avalanche,
  Fantom, Arbitrum and Optimism — now wants an API key; polygon-rpc.com and rpc.ftm.tools want one too, so
  Polygon and Fantom read nothing at all. Each network now has two or three keyless servers that answer
  (PublicNode, dRPC, 1RPC and the networks' own), for balances and sending alike.
- **Dogecoin no longer runs out of requests.** Its only explorer, BlockCypher, allows 200 requests an hour
  and one wallet scan takes about forty, so after a few refreshes Dogecoin read "unknown" until the hour
  was up. BitPay's Bitcore now reads it first, with BlockCypher behind it; a send that BlockCypher
  refuses is relayed through Bitcore. A Dogecoin server chosen in Settings is still the only one asked.
- **Bitcoin and Litecoin history fall back like their balances do.** History asked one server only, so
  over Tor the Activity screen could show no Bitcoin at all while the balance read fine.
- **Zcash balance when Blockchair refuses** (it blacklists busy IP addresses for a day — Tor exits too):
  read from 3xpl instead. Sending ZEC still needs Blockchair's list of coins; when it refuses, Send says
  so and nothing is broadcast.
- Balances refresh in the background every two minutes rather than every minute (prices still every
  minute); unlocking, switching wallets and sending refresh at once, as before. The free explorers this
  wallet reads rate-limit hard, and a refused read is a balance nobody can see.

### Your money first, everywhere

- **Your assets list shows what you hold first**, biggest value first. It used to keep the catalog
  order inside a fixed-height box with a hidden scroll bar: Bitcoin, Ethereum, Litecoin, Dogecoin and
  TRON at $0.00 filled it, and the coins someone actually held were below the fold — "my coins don't
  show". Coins at zero now fold behind one "show N more" button.
- **Imported phrases are searched at other wallets' paths.** A phrase from MetaMask, Ledger Live,
  Phantom, Solflare, TronLink or an older Bitcoin wallet can hold coins at addresses this wallet does
  not use by default — a second MetaMask account, Phantom's further Solana accounts, Solflare's old
  path, legacy "1…" and nested-SegWit "3…" Bitcoin and Litecoin addresses. Each wallet is checked once
  by itself (Settings → wallet → Search now does it again); what is found shows in its assets as
  view-only, named after the app whose path it is. On the BIP39 test phrase it finds SOL at six such
  paths.
- **Market**: the "this wallet" column says what you hold of each coin ("2.197388 SOL · $258.41")
  instead of "Accepted · address ready" in English on every row. A coin's chart and 24-hour stats fall
  back to KuCoin, Bybit and CoinGecko when Binance refuses (it refuses many Tor exits, which left an
  empty chart frame); when no source answers, the chart says so.
- **Send opens on the coin you hold the most of**, until you pick one — it opened on Ethereum at
  0 ETH whatever the wallet held.
- **TRON tokens no longer vanish** when Tronscan rate-limits: USDT and USDC are then read from
  TronGrid.
- Prices under one unit show four significant digits ("$0.2486", not "$0.248600"); Activity shows
  "+0.000009698659" instead of an explorer's eighteen decimals (the CSV export keeps every digit);
  amounts follow the wallet's number format.
- **Everything on these screens is in your language**: the first wallet's name, the market status,
  network lines on Send and Connect, staking descriptions and Tor's status messages were English in
  every language.
- **Tor takes the next free port** when 9250 is in use (two copies of the wallet side by side made the
  second Tor exit at once), and a Tor-only wallet tries a failed Tor start again by itself.
- The connection chip was blank on a plain direct start; it says DIRECT now.

### A coin is one coin, on every network it lives on

- **USDT is one asset, not "TRC-20".** Tether on TRON, Ethereum, BSC, Polygon, Arbitrum, Optimism and
  Avalanche shows as ONE row with the total and the networks named under it ("USDT · TRON · Polygon");
  its page lists each network. The same holds for USDC and for ETH on Ethereum and the rollups. A token
  on a single network shows as the coin too ("Tether USD", "USDT · TRON").
- **USDT and USDC are read on BSC, Polygon, Arbitrum, Optimism, Base and Avalanche** (a `balanceOf` call
  to each contract — every contract and its decimals checked on its own chain) and **sent on their own
  network**, the fee paid in that network's coin.
- **Receive USDT or USDC on the network you choose**: chips for each network switch the address and the
  QR, and the warning names that network.
- **Swap says where the money comes from**: the wallet, its balance of the coin (click it to swap it all),
  and a quote that arrives by itself as you type, with the fee's value in your currency.

### Beta

- **The app is a beta now** ("Beta 1" where the version was). **Check for updates follows the beta
  channel**: a beta reads every recent release, pre-releases included, and installs the newest — the
  next beta, then the full release. A full release never sees a pre-release. Versions are ordered as
  Semantic Versioning orders them (4.10.0-beta.2 < 4.10.0). The release workflow publishes a version
  with a suffix as a GitHub pre-release; the installer takes the numeric part for the file version.
- **Faster**: the Bitcoin-family scan and every token read (TRON, Ethereum, the EVM networks, Solana,
  TON) run at once instead of one after another, and the list and total update as each one answers;
  the market's price lines load four at a time instead of one by one with a pause between.
- **Lock screen**: a line in Phobia's voice that changes every time it locks, instead of the
  explanation about the seed; "Advanced" and "Forgot password?" side by side, the same small size.
- **Icons**: activity icons are drawn in a fixed box (no more off-centre glyphs) in the theme's own
  colours.
- **Fields**: a field inside its own rounded container (Swap's amount) no longer draws a dark box of its
  own when focused.
- **Themes retired**: Bitcoin, Matrix, Abyss, Kraken, Solarized, Monero and WhiteBit. A wallet on one of
  them moves to Phobia.
- **Floating crystals are off** (they read as stray pixels); Settings → Appearance turns them back on.

### Market, Activity and Security, made for watching your money

- **A real exchange chart.** The coin chart is laid out like Kraken's: the price axis on the right
  with the last price tagged on it and a dashed line across, a volume band of its own under the price
  area, a crosshair on both axes (price at the pointer's height, time underneath) and the hovered
  candle's open, high, low, close, change and volume along the top. Candle mode drew **no candles at
  all** before — the candle and volume layers had no size, so nothing they drew was rendered.
- **Activity in time order, with an icon for every event.** The local events (unlocks, settings) were
  listed before the chain's transfers, so a September unlock sat above an October payment; the feed is
  now newest-first across both, under Today / Yesterday / date headings. Received, sent, swap, the
  vault, Tor, the network, the duress password, keys and connections each have their own icon and
  colour; transfers show what they are worth today. "Recent transactions" on Portfolio lists transfers
  — it listed every event, unlocks included. The leftover English ("clearnet blocked", "IPv6 only",
  "Monero node"…) is translated.
- **Security on a par with privacy.** The password is asked again before every send (on by default;
  Settings → Security), checked by opening this wallet's vault with it — a duress password does not
  confirm a send from the real wallet. It is scored in the Security Center, and one button there,
  "Turn on recommended protection", switches on every protection the wallet scores.
- **Your assets are this wallet's.** Accounts found at other apps' paths stay out of the assets until
  you switch them on (Settings → Wallets → Show found accounts); when shown, their tokens say whose
  they are ("Tether USD · TronLink, account 3"). Every wallet's balance and the total can be shown in
  the wallet switcher — an extra, off by default.
- **Logos for Stellar, Cosmos, NEAR, Nano and Decred**, in the supplied icon pack's rounded-square
  style (Nano and Decred from the pack itself; sources in `brand/coin-icons/`).
- In-app News has a note for this beta.

### Umbrella is now Phobia — a new name and a new look

- **The wallet is called Phobia Wallet.** Same code, same keys, same vault: nothing about anyone's money
  moves. The data folder and the installer's identity stay as they were, so installed and portable copies
  update in place.
- **Phobia files, named the way people say them.** A beta's downloads carry its beta number —
  `PhobiaWallet-Setup-Beta-1.exe`, `PhobiaWallet-Beta-1-win-x64-portable.exe`,
  `PhobiaWallet-Beta-1-linux-x64.tar.gz` and `SHA256SUMS-Beta-1.txt` — and Windows lists the program as
  "Phobia Wallet Beta 1"; a full release keeps its version number. The program is `Phobia.exe` on Windows
  and `phobia-wallet` on Linux. The `UmbrellaWallet-` copies are no longer attached: no released version
  downloads its own update (4.9.0 only reads the version and links to the releases page). An upgrade
  removes the old `Umbrella.exe` and its shortcuts; a pin on the old exe needs pinning again.
- **A new logo** — two cut crystals, drawn as vectors so they are sharp from the 16 px title bar to the
  installer — and a new app icon rendered from it at every size. The launch screen shows the large
  Phobia crystal.
- **Phobia midnight violet is the default theme** — bold and quiet: a near-black page with a breath of
  violet, charcoal cards on hairline edges, one solid violet for every call to action, headings in a clean
  sans. The only scenery is a range of crystal mountains along the bottom of the lock and setup screens.
  An install still on the old gold default moves to it once; gold stays in Settings as Honey gold.
- **Two logos, each used once.** The two crystals are the main logo (title bar, sidebar, app icon, QR
  codes, the lock and welcome screens); the large crystal is the secondary one (launch screen and the
  balance card), re-coloured to each theme. Where a logo used to be repeated, small drawings now say what
  the card is about: a shield for "your keys", a rising chart for the market, a dashed line in a chart
  with nothing to show yet.
- **Phobia's own effects, each with a switch** (Settings → Appearance → Animation) — and cheap: they run
  at a low frame rate, pause whenever the window is not in front, and the card shine is a single sweep
  every few seconds (continuous 60-frame effects measured at over half a CPU core): crystals floating
  slowly up behind the page, crystal glints twinkling across it, and a sweep of light across the balance
  card. The large crystal sits at the balance card's edge with its own light, a small crystal marks each
  section heading, and faint crystal mountains hold the bottom of the wallet screens. Umbrella's rain is
  gone; stickers are off by default (Settings → Appearance → Stickers brings them back).
- **Every other theme was brought into the same design**: each page has the soft glow of its own accent,
  and the logos and mountains take the theme's hue.
- **Brand kit** in `brand/`: both logos, the channel picture, the colours, and posters (portrait and
  landscape) in all six languages, rendered from real screens of the wallet in each language.
- The Telegram channel picture inside the wallet was still the umbrella; it is the Phobia crystal now.
- The coin status on Receive and the asset pages ("Ready", "Receive only"…) was English in every
  language; it follows the wallet's language now.
- **Linux:** the tarball now carries the Phobia icon and `install-desktop-entry.sh`, which adds the
  wallet to your application menu (pointing at wherever you extracted it).

### Monero seeds in every language Monero offers

- **Import a Monero wallet from its own 25-word seed** — the one the Monero GUI, Feather, Cake Wallet and
  MyMonero show — in any of Monero's 12 languages: Chinese (simplified), English, Dutch, French, Spanish,
  German, Italian, Portuguese, Japanese, Russian, Esperanto and Lojban. It was refused before (reported
  with a Chinese seed). It imports as a Monero-only wallet holding exactly that account.
- Pasted the way people keep them: Chinese with or without spaces, numbered lists, any case, the short
  first letters Monero itself accepts, and Spanish words typed without their accents.
- A typo is named as one: when all 25 words are Monero words but the checksum word does not match, the
  import says so instead of "invalid phrase".
- **Optional "scan from"**: a Monero seed does not record its age, so the import screen asks — a block
  height or the day the wallet was made (a week's margin is added). Left empty, the first scan reads the
  whole chain: slower, but nothing is missed.
- Pinned: every language against an independent implementation's keys and address, the wordlists
  byte-for-byte against Monero's source, random keys round-tripped in all 12, and the date-to-block table
  re-read from a public node.

### Monero: the wallet service could not be talked to, and a restore missed older funds

- **Fixed: every call to the bundled Monero wallet service was rejected.** Monero's HTTP server (the same
  code in monerod and monero-wallet-rpc) does not read a request body sent in chunks, and every request
  went out that way — so starting the service, reading the balance and sending all failed with "Invalid
  Request". Found by asking two public Monero nodes the same question both ways; the wallet now sends a
  body of stated length, and a test checks that exact body against a real node.
- **Fixed: restoring the wallet lost Monero older than a month.** A Monero wallet created on a device
  scanned only the last ~30 days, so on a new PC or after a wipe, anything received earlier was never
  found. It now scans from block 3,700,000 (2026-06-19, before Umbrella's Monero account could exist at
  all). A wallet an older build created is set aside — renamed, not deleted — and restored again over the
  full range, once. The first scan takes longer; nothing is missed.

### NEAR history

- **Activity now shows NEAR transfers** to and from the wallet's account, read from NearBlocks — the
  indexer the Send screen already links a NEAR transaction to. A NEAR node keeps no per-account index, so
  history needs one; NearBlocks is on the list of who can see your addresses, as contacted while history
  is read.
- Only plain transfers of successful transactions are listed; contract calls are left out rather than
  shown with a NEAR amount they did not move. Amounts are read from NearBlocks' raw numbers as decimals, and
  a transfer too large for that (millions of NEAR) is still shown rather than dropped.
- Not listed yet: NEAR that a **contract** sends you (some exchange withdrawals, unwrapping wNEAR) —
  those arrive inside someone else's transaction, not as one of yours. Your balance includes them.

### Nano (XNO): receive and balance

- **A Nano account from the same recovery phrase** — `m/44'/165'/0'`, the path Ledger, Trust Wallet and
  Nault's BIP39 mode use, so the phrase shows the same account there. Nano signs with ed25519 over
  BLAKE2b instead of SHA-512; the whole pipeline (seed → private key → public key → address) is pinned to
  the Nano documentation's own test vector, so a wrong step fails the build instead of producing an
  address nobody can spend from.
- Addresses are checked by their BLAKE2b checksum; the old `xrb_` prefix is accepted as the same
  account, and a pasted Nano address is recognised by its checksum.
- **The balance counts receivable XNO.** Nano holds incoming funds as "receivable" until a signed receive
  block pockets them; that money is yours either way, so it is shown. Sending — and pocketing — needs
  signed blocks with proof of work, which this build does not do yet: the row says "Receive only", and the
  note says to restore the phrase in Nault or a Ledger to move it.
- The node is choosable (Nano.to, NanoSLO, SomeNano) with failover, and all three are named on the list
  of who can see your addresses.

### Switching wallets is one click

- **The wallet name in the sidebar (and the wallet chip in the top or bottom bar) now opens a switcher**
  listing every wallet, with its colour tag; one click opens that wallet — no trip through Settings.
  "Manage or add wallets…" still leads to Settings → Wallets.
- **Ctrl+Shift+W** jumps to the next wallet, wrapping round; the **Ctrl+K** palette lists your other
  wallets by name.
- The next wallet is opened BEFORE the current one is closed, with a notice while its vault is being
  unlocked — the screen no longer drops to the lock screen in between — and a second click cannot start
  a second unlock on top of the first.
- The lock screen deliberately does **not** list your wallets: it would show their names to anyone who
  can see a locked screen. Unlock, then switch.

### Decred (DCR): receive and balance

- **A Decred account from the same recovery phrase** — `m/44'/42'/0'/0/0`, the account Trust Wallet,
  Ledger and Exodus use. Decred's own wallet (Decrediton) derives from a different kind of seed and will
  not show it; the chain note says so rather than let the two be confused.
- Decred addresses look like Bitcoin's and are not: the key hash is RIPEMD-160 of **BLAKE-256** and the
  checksum is a double BLAKE-256. BLAKE-256 (the SHA-3 finalist — not BLAKE2) is written from its
  specification and pinned to its published digests; addresses are pinned to Decred's own dcrd vectors
  and to Trust Wallet's phrase-to-address vectors, with and without a passphrase.
- The balance is the unspent DCR dcrdata reports for the address; an answer that is not one reads as
  unknown, never 0. Sending needs Decred's own transaction format and is not here yet — the row says
  "Receive only".

### History for XRP and Stellar

- **Activity now shows XRP and XLM transactions** — including ones made before this wallet was opened.
  Each is read from the same server the balance already comes from (the one you chose, or the
  default), so no new party learns your address.
- **XRP shows the amount that was delivered**, never the Amount a transaction names. A "partial
  payment" can claim a large Amount and deliver a sliver — reading the claim is how exchanges have been
  tricked into crediting money that never arrived. Failed payments and non-XRP payments are left out.
- Stellar shows native payments and the account's creation; other assets and failed transactions are
  left out.
- A payment you sent from this wallet and the same payment read back from the chain are one row.
- **Cosmos Hub history stays off, on purpose.** Its public servers prune their transaction index: a
  search for an account with known sends answered once in nine tries and said "none" the other eight.
  An ATOM history that is usually empty for a reason you cannot see would be worse than the note that
  says it is not read.

### Updates arrive by themselves — and still install only when you say so

- **The wallet now looks for a new release on its own** — shortly after it starts, then twice a day —
  downloads it, and tells you with a strip across the top: "Umbrella vX is downloaded and verified —
  Restart and update". The release notes are one click away.
- **Every download is checked twice.** The file is kept only if its SHA-256 matches both the release's
  `SHA256SUMS` list and GitHub's own digest for it; if the two disagree, or the file does not match,
  it is deleted and nothing is installed. It is hashed again right before it runs, so a file swapped in
  the download folder afterwards is caught too.
- Only a **newer** version is ever offered (an old release cannot be pushed back as an "update"), only
  from this project's own release downloads, and never a draft or pre-release.
- **Installing always takes your click.** Setup installs upgrade in place, the portable exe replaces
  itself and restarts, Linux gets the verified tarball to unpack. The vault is locked first; the data
  folder is never touched.
- Both the check and the download go through Tor when it is on, carry nothing about you, and can be
  switched off in Settings → Updates. The counterparty list now names GitHub's API and download hosts
  as contacted automatically.

### The Send picker shows what each coin holds, in the wallet that is open

- **Every coin in the Send picker now shows its balance** — in the active wallet, which the picker names
  — with its value in your currency beside it. Choosing what to send is also seeing whether there is
  anything to send.
- An unread balance reads **"—"**, never a zero standing in for "unknown"; one shown from the cache says
  it is the last known amount. Max and the percentage buttons refuse an unread balance instead of
  treating it as empty.
- **Fixed: ETH on Arbitrum, Optimism, Base, Linea and zkSync Era always showed "Available: 0"**, and Max
  said there was nothing to send. The picker looked the balance up by the network key ("ARB") while the
  row is held as ETH. Those entries now read ETH, and their fiat estimate uses the ETH price.
- **Fixed: the Send screen could reset itself on the one-minute refresh.** The picker was emptied and
  refilled every time balances updated, which moved its selection — enough to drop a review in progress
  or the coins chosen in coin control. It is now updated in place.
- An EVM network that does not answer no longer makes a holding vanish until the next refresh: the row
  stays, marked as the last known amount.

### Zcash can now be sent, not only received

- **Every coin in the wallet can now be spent.** Zcash was the last one that could take money and not
  move it. Transparent (`t1…`) sending is here: a v4 Sapling transaction signed with the **ZIP-243**
  digest, bound to the consensus branch id in force at the height it expires under — so a signature
  made for Zcash cannot be replayed onto another fork of it. It expires before the next network
  upgrade, as Zcash's own wallet does, so it can never outlive the rules it was signed under.
- The digest is pinned to **Zcash's own signature-hash vectors**, 25 of them, covering every hash type
  including the awkward ANYONECANPAY / NONE / SINGLE combinations. The first run failed all of them and
  was right to: Zcash prints these hashes byte-reversed. The wire format is checked against a live
  mainnet node, which decodes a transaction built exactly as a send is and stops only at the invented
  coin it spends.
- The fee is **ZIP-317**, the rule every Zcash node applies, worked out together with coin selection
  because it depends on how many coins pay for the transaction. Change smaller than Zcash's own
  54-zatoshi dust limit goes to the fee instead of becoming an output no node would accept.
- Addresses are decoded by their **two version bytes**, not by the `t1` / `t3` letters. A Bitcoin
  address pasted into a Zcash send is told it belongs to another chain, and a shielded `z…` or `u1…`
  address is told plainly that this wallet holds transparent Zcash only — rather than "invalid
  address", which would be a lie about which one of us cannot do it.
- Unconfirmed coins are never spent, the signing key is checked against the address you reviewed, and
  the transaction id is computed **before** the broadcast — so an answer that never arrives is settled
  against the chain and shown as Pending, never as a failure with a Retry button that could pay twice.
- Zcash here is still the **public** side of Zcash. Shielded sending is a different scheme, and the
  wallet says so instead of letting the coin's reputation imply privacy it is not providing.

### zkSync Era sends, and every EVM network prices its own gas

- The wallet signed every EVM transfer with a flat **21,000 gas** — right on Ethereum and its
  EVM-equivalent chains, and wrong on zkSync Era, which is why that network was honestly left
  receive-only. The gas limit is now **the chain's own estimate** for that exact transfer (+20%, never
  below 21,000), so zkSync Era sends and every other network is priced by itself rather than by
  Ethereum. A live check reads 178,472 gas on zkSync against 21,000 on Ethereum.
- **Linea could be chosen in the Send picker but never confirmed** — the confirm step matched a
  hand-written list of networks that had not been updated, so it answered "prepare first". The list is
  gone: the sender's own registry decides, and a test now fails if the two ever disagree.

### A lost answer is no longer called a failure

- Bitcoin, Litecoin, Dogecoin and Bitcoin Cash sends: an explorer answering **"already in the mempool"**
  (which it does with an error code) was being reported as a rejection. It means the opposite — the
  network has your transaction. Pressing Retry after that could spend a different set of coins and
  **pay the recipient twice**. That answer now counts as sent, and so does a transaction the wallet
  finds on the explorer after an unclear reply.
- The same for Ethereum and every EVM network, including token sends and swap deposits: "already
  known" counts as sent, a refusal on the node's own terms (funds, gas, signature) counts as not sent,
  and **anything else is checked against the chain** by the transaction's own hash — which the wallet
  now computes before sending — instead of being reported as a failure.
- When it still cannot be settled, the send is shown as **Pending with its transaction id** and is
  never offered as a retry, with an explanation of why sending again could pay twice.

## [4.9.0] — 2026-09-23 — every coin sends, and the code opens up

### Licence: MIT (trademark kept)

- The code is now under the **MIT License** so forks, patches and independent audit are allowed.
- **Brand** (“Umbrella Wallet”, “the fear”, logos) stays under [TRADEMARK_POLICY.md](TRADEMARK_POLICY.md).
- Why: [LICENSE_CHANGE.md](LICENSE_CHANGE.md). Contributing: [CONTRIBUTING.md](CONTRIBUTING.md).

### Malware residual risk (honest UX)

- Security Center now states that **malware on this PC can still steal an unlocked seed**, and points
  at [docs/HARDWARE_WALLETS.md](docs/HARDWARE_WALLETS.md).
- **H.1 PSBT** remains the practical bridge to Ledger/Trezor/air-gap today; **H.2** USB device
  signing is the next P0.
- `SensitiveBytes` zeroes key material buffers after vault KDF / seal work (best-effort; does not
  defeat a compromised user session).

### Every coin the wallet shows can now send

Stellar, NEAR, XRP, Cosmos, Polkadot and Solana tokens joined the list; what follows is each of them.

### Stellar (XLM) can send

- Native XLM to any Stellar address, signed on this PC. The transaction is byte-for-byte what the
  Stellar Go SDK builds (pinned to its own test envelopes), with a five-minute window after which it
  can never be included.
- **A memo field**, right under the address: an exchange credits a deposit by its memo, and without
  it the money reaches the exchange but not your account there. The review shows the memo that will
  be signed and whether it is an ID or text — or says there is none.
- The first payment to an address that is not an account yet creates it, and must be at least 1 XLM;
  the review says that 1 XLM stays locked there as the account's minimum balance. What you can send
  leaves your own account's minimum balance behind.
- Submitted once. If the network's answer never comes, the wallet asks about that exact transaction
  and, if it still cannot tell, says until when it could be included — it never offers a retry that
  could pay twice.
- **Limits:** muxed `M…` addresses are refused for now (use the `G…` address and a memo); only native
  XLM, not Stellar tokens.

### NEAR can send

- NEAR from your implicit account to any `.near` name or implicit account, signed on this PC. The
  transaction is byte-for-byte what near-api-js builds (pinned to its own signed-transfer test).
- Checked before anything is signed: a named destination must exist (a transfer to a missing one
  fails on chain and costs gas), a new implicit account needs at least 0.002 NEAR to pay for its
  storage, and what you can send leaves your own account's storage paid for.
- Submitted once; an unclear answer is checked by the transaction's hash and never offered as a
  retry. **Limits:** sending to a `0x…` account that does not exist yet is refused; staked NEAR and
  your own named accounts are not shown.

### XRP can send

- XRP to any classic `r…` address, signed on this PC. The payment is byte-for-byte what xrpl.js
  signs (pinned to its own wallet tests, including one with a destination tag).
- **A destination tag field**, right under the address: exchanges credit a deposit by it. The review
  shows the tag that will be signed — or says there is none.
- Checked before anything is signed: an address that requires a tag is not sent to without one; one
  whose owner asked not to receive XRP, or that only takes approved senders, is refused; a
  destination that is not an account yet needs at least the network's base reserve (read from the
  server, 1 XRP today), which the review says stays locked there. What you can send leaves your
  own account's reserve behind.
- Submitted once. Only a validated ledger is final on the XRP Ledger, so the wallet waits for one:
  included, failed (only the fee charged), or past the payment's last ledger and never included.
  If it still cannot tell, it says so and never offers a retry that could pay twice.
- **Limits:** X-addresses (`X…`) are refused for now — use the `r…` address and its tag; only XRP,
  not issued tokens.

### Cosmos Hub (ATOM) can send

- ATOM to any `cosmos1…` address, signed on this PC. The transaction is byte-for-byte what cosmjs
  signs (pinned to its own three signing vectors), with **a memo field** for exchange deposits; a
  Hub node's own decoder reads the memo back in a live check.
- Before anything is signed: the node must say it is on `cosmoshub-4` — a signature for another chain
  is never made; the gas is what the node's own simulation of the transfer used, and the fee is the
  fee market's current price with room for it to move. What you can send is the *available* balance;
  staked ATOM is not part of it.
- Broadcast once. A transfer carries a timeout height about five minutes out: until a block holds it,
  or that height passes without one, the wallet says so and never offers a retry that could pay twice.
- **Limits:** only ATOM to Cosmos Hub addresses — no IBC transfers, staking or other tokens.

### Privacy page

- The Stellar, NEAR and XRP servers are now listed as learning where a transaction entered the
  network, as every other chain that sends already was. A test fails the build if a chain can send
  through a server the page does not say that about.
- The explorers a sent transaction links to — StellarExpert, NearBlocks, the XRPL Foundation's
  explorer, Mintscan and Subscan — are listed as link-only, as the others were. The Asset Hub servers
  are now listed as learning where a transaction entered. A test fails the build if the
  Send screen links anywhere the page does not name.

### Polkadot (DOT) can send

- DOT from your Polkadot account to any Polkadot address, signed on this PC with sr25519 — the same
  account Polkadot.js, Talisman, SubWallet and Nova show for your phrase. Transfers go from Asset Hub,
  where Polkadot balances have lived since the 2025 migration.
- **Built from what the running chain says.** The transfer's pallet and call, their argument types and
  the full list of transaction extensions come from the runtime's own metadata; if a runtime upgrade
  changes any of them, the wallet refuses to sign instead of guessing. (On its first live run this check
  found an extension the wallet did not know yet.)
- **Checked by the node before it is sent:** Asset Hub validates the signed transfer — signature,
  era, nonce, fee — and only then is it broadcast. The signing itself (Merlin transcripts on STROBE and
  Keccak, schnorrkel on ristretto255) is pinned to published transcripts and to signatures Polkadot.js
  made, and every signature is verified before use.
- The existential deposit (0.01 DOT) is kept: a transfer cannot empty the account, and a first
  transfer to an empty address must be at least the deposit. The fee is the chain's own estimate.
- Submitted once and followed through finalized blocks; whether it succeeded is read from the block's
  events. A transfer is valid for 64 blocks (about six minutes): until then an unclear outcome is said
  as it is, never offered as a retry.
- **Limits:** DOT on the relay chain (if any is left there) is shown in the balance but not sent from.

### Solana tokens (SPL) can send

- USDC, USDT, BONK, JUP and every other token of Solana's original token program, from the Send
  picker. The transfer is TransferChecked — the token program itself re-checks the mint and its
  decimals — between the two wallets' associated token accounts.
- When the recipient has no account for that token yet, the same transaction creates it and your SOL
  pays its rent; the review says exactly how much, read from the network.
- Before signing: the mint's program and decimals are read from the chain, not from the holdings
  list; a token account or a program address given as the destination is refused — ask for the
  wallet address.
- Checked against mainnet itself: the account derivation reproduces the accounts real wallets hold
  their USDC and USDT in, and a validator runs the whole transaction (create + transfer) in a live
  simulation.
- **Token-2022 tokens send too** — PayPal USD among them. The account is derived with the mint's own
  program, and a mint is only offered when its extensions cannot change what a plain transfer does:
  a transfer fee, a transfer hook, a paused or non-transferable token, accounts that start frozen, or
  a display amount the issuer scales are refused in plain words, and those rows stay "Receive only".
- **If the issuer can freeze or seize the token, the review says so** before you send. (Solana's own
  runtime warns about this when it creates an account; you should read it first.)

### Solana sends are followed to the end

- A SOL send used to report success the moment a server accepted it, and report failure — offering a
  retry — whenever the answer got lost, even though the transaction may already have been on its way.
  Now the transaction id is known before anything is sent, and the wallet follows it until a
  confirmed block holds it or its blockhash expires. An answer it cannot settle is said as it is and
  never offered as a retry that could pay twice.
- The Solana server you choose in Settings is now used for sending too, not only for balances; the
  listed servers back each other up otherwise.
- Amounts with more than nine decimals are refused instead of silently cut; a first transfer to an
  empty address below the network's rent minimum, or one that would leave your account below it, is
  refused before signing with the exact figure (read from the network, not assumed).
- Messages are compiled by one shared builder, checked against the Solana SDK's own program-address
  vectors and, in a live check, run by a mainnet validator's simulation.

### The home screen

- Your balance card stays first. Beside it, the balance as a line of light for 1D, 1W, 1M or 1Y:
  today's holdings at each moment's price — not a record of past balances, and it says so. Prices
  are asked for every listed coin, never only the ones you hold, so the requests do not say what
  you own.
- Your assets beside recent transactions when the window has room. On the right: the market in
  three tabs, a way into it, four theme swatches, allocation and your address.
- Switching language now also changes the balance card's own text.

### Fixed

- **Connect (watch-only addresses and exchange balances), NFTs and Staking had no way in** since
  4.5.0 — the redesign removed their buttons. They are in Discover and the command palette again, and
  a test now fails the build if any page loses its way in.
- The Send screen listed the coins it could send in prose, and the prose had drifted: it left out
  Dogecoin, Cardano and tokens, and called Monero receive-only while it sends. It now points to the
  picker, which is built from the list the send code checks.

## [4.8.2] — 2026-09-21 — the Windows build, for real

The same wallet as 4.8.0 and 4.8.1, which both shipped for Linux only. The Windows build checks the
Tor and Monero it bundles against their projects' own signatures, and stops if it cannot. It stopped
twice, as it should — not because a signature was wrong, but because the newer gpg on GitHub's build
machine could not read Windows paths, so the Tor Project's key never imported, from any source.
4.8.1's entry blamed the keyservers; the build log, once it said why, showed otherwise. Nothing was
shipped unverified.

- gpg is handed paths it can read (MSYS paths for Git for Windows' gpg).
- The Tor Project's public signing key is kept in this repository, reviewed like code. It is used only
  because its fingerprint is the pinned one; when Tor rotates a signing subkey the check fails closed
  until the file is refreshed.
- The build says which gpg ran, which key source failed and why.
- A new CI job stages the bundled Tor and Monero, signatures required, on Windows for every change —
  so this is found on a pull request, not on release day.

## [4.8.1] — 2026-09-21 — the Windows build of 4.8.0

The same wallet as 4.8.0, released again because 4.8.0 shipped for Linux only. Its Windows build
stopped where it should: the release checks the Tor it bundles against the Tor Project's own
signature, and the keyservers it asked for Tor's signing key either served the key without its user
ID or refused the build machine. Nothing was shipped unverified.

- The key is now fetched first from the Tor Project's own key directory, the source its docs name.
  Wherever it comes from, it is used only if its fingerprint is the pinned one.

## [4.8.0] — 2026-09-21 — the gold design, Taproot and PayJoin, and balances you can trust

A new look, and a lot underneath it. The wallet is gold light on black, its logos follow whichever
theme you pick, and its charts are lines of light. Underneath: Taproot wallets are found and spent,
PayJoin and PSBT arrive for Bitcoin, any ERC-20, TRC-20 or jetton you hold can be sent, and XRP,
Stellar, Cosmos, NEAR and Polkadot can receive and show a balance. And the reason so many balances
said "server did not respond" — a timeout treated as a cancel, and a refresh that asked too much —
is fixed.

The fund-safety and honesty work from the roadmap's P0 queue is below it: a balance the wallet could
not read never reads as zero, and a send never leaves by a route you did not choose.

### A balance the wallet could not read no longer reads as zero

- An explorer that rate-limits, a node that is down, a request the kill-switch refused: each used to
  leave the row showing **0.000000** at **$0.00**, with exactly the confidence of a genuinely empty
  address. That is the wallet telling somebody their money is gone. Unread balances now show **—**
  with the reason underneath.
- A number from the last successful read is kept and labelled as such rather than blanked or passed
  off as current. A real zero from the chain is still a real zero — an empty address is an answer.
- The portfolio total leaves out what it could not read **and says how many assets that was**, instead
  of quietly summing the rest into a wrong number that looks like a right one.

### A send whose route is not the one you chose is refused

- Tor on in Settings but not connected, Tor connected but the traffic routed elsewhere, a proxy typed
  and never applied, or the Tor-only kill-switch armed with nothing to route through: each now blocks
  the send, at Review **and** again at Confirm, because Tor can drop in between. A broadcast is the one
  request that ties an IP to specific coins permanently.
- Asking for nothing still sends over the open internet — that is your choice, and the review already
  says what it costs.

### First run says the things that cannot be said later

- Before a seed exists: non-custodial software by **the fear**, not a financial institution; no
  guarantee of anonymity on a transparent chain; and nobody — including the author — who can restore
  a lost recovery phrase. Plus 18+ and the Terms and Privacy Policy, in all six languages.
- It gates create, import and unlock. Acceptance is recorded against a version of the wording, so
  changed wording asks again.

### Honest wording

- The wallet called itself an "anonymous crypto wallet" and offered "Tor · anonymous traffic". Tor
  hides an IP; it does not make a public ledger private. It now says non-custodial, no account, and
  "hides your IP" — in every language, with a test that refuses absolute privacy claims in any of them.

### The gold design

- **Umbrella**, the theme every new wallet starts on, is now gold light on black: near-neutral blacks,
  cards a step up from the page with hairline borders, white type, and long arcs of gold light behind
  the window. The previous look is still there as **Navy · the classic blue** (Settings → Appearance).
- **The sidebar has names.** The sections are listed with their labels; the page you are on sits on a
  warm wash of the accent. The panel carries the Umbrella mark, the open wallet, and at its foot where
  requests are going, the version and the lock.
- **The action keys are flat tiles** — dark, with the accent in the icon.
- **Charts are lines of light.** The market chart, its sparklines and the movers use a smooth line in
  the accent with a soft glow and a wash under it, and a lit dot where it ends. The curve passes through
  every price and never overshoots a high or low the data did not reach. Up or down is still said in
  green or red, by the figures.
- **Every logo follows the theme** — the mark, the wordmark, the umbrella and the canopy, gold on the
  default theme, blue on Navy, and so on. Only the desktop icon keeps fixed colours, and it is new.
- The Market lists show each coin's mark, price and change, and the table no longer runs the 24h change
  into the status column on a narrower window.

### Fixed — balances that read "server did not respond"

- A request that **timed out** was treated as if you had cancelled it: one slow explorer aborted the
  whole Bitcoin scan, the backup servers were never asked, and the other chains' refresh stopped too.
  Bitcoin, Litecoin and Dogecoin showed as unreadable while a server that would have answered sat unused.
- Busy explorers (429) are now waited out and asked again, a few requests at a time per server; a
  definite answer — refused, unknown host, a 4xx — is returned at once.
- A refresh no longer re-walks twenty addresses on every branch: a full walk runs on unlock and every
  30 minutes (Dogecoin every 2 hours), and in between the wallet re-reads every address it has issued or
  seen used plus three past it. **Limit:** money sent to an address far beyond those, by another wallet
  on the same phrase, appears at the next full walk rather than the next refresh.
- Locking now forgets the previous wallet's scans, so the next wallet — or the hidden one — can never
  have a send planned from someone else's coins.
- **Cardano** read as unavailable on every new wallet: Koios answers an empty list for an address that
  has never been used, and that was taken for "no answer". It is a real zero, and now reads as one.
- **Zcash** asked Blockchair on every sixty-second refresh — about 1,400 requests a day — until
  Blockchair blacklisted the IP. An answer is now reused for ten minutes. Trezor's server, which now
  refuses everything but Trezor Suite, is no longer asked.
- **Monero** with its service off said the server did not respond. It now says the service is off.

### Fixed — Activity overstated Bitcoin you sent

- A payment that returned change to the wallet showed the change as money sent: paying 0.001 BTC from
  an address holding 0.01 appeared as **0.00999 BTC sent**. A later payment funded only by that change
  did not appear at all.
- Each transaction is now judged against every address the wallet has — receiving and change, SegWit
  and Taproot — so "sent" is exactly what left the wallet, and the change addresses' own history is
  read. Bitcoin, Litecoin and Bitcoin Cash.
- **Previous addresses** on the Receive screen now say what each one holds, from the last complete
  scan — or "not checked yet", rather than a number the wallet has not confirmed.

### Solana tokens are shown

- The wallet now reads the SPL tokens at your Solana address — USDC, USDT, PayPal USD, JUP, BONK and
  the rest — under both of Solana's token programs, with the decimals each token's mint reports.
- A token account does not say what the token is called, and names on Solana are free to invent, so
  the wallet names only mints it knows (each checked on-chain before it went on the list). Any other
  token is shown by its mint address as **unverified** and folded away with suspected spam — airdropped
  lure tokens are common there.
- If the read fails, the tokens you already saw stay on screen rather than vanishing.
- **Not yet:** sending SPL tokens.

### Fixed — new chains: prices, and a balance server that is down

- Stellar, Cosmos and NEAR shipped without a price source, so their fiat value read **$0.00** —
  right only while the balance was also zero. They are priced now, and a test fails if any chain the
  wallet shows has nowhere to get a price from.
- Public servers go down: during testing Polkadot Asset Hub's default server stopped answering minutes
  after it had worked, and the wallet (correctly) said "could not read". Now, if you have not chosen a
  server, the XRP, Stellar, Cosmos, NEAR and Polkadot balances try each listed server in turn before
  giving up. If you **have** chosen one, only that one is asked — your addresses never go to a server
  you did not pick.

### Polkadot: receive and balance

- A Polkadot (DOT) account that is **the same one Polkadot.js, Talisman, SubWallet and Nova show** for
  your phrase. Polkadot does not use the BIP-44 scheme every other coin here uses: it derives an
  sr25519 key from the phrase's entropy. The wallet does the same, and each step is checked against
  published output — the curve arithmetic against RFC 9496's own values, the full phrase-to-address
  path against Parity's `subkey` tool, the address format against Polkadot.js.
- The balance is read directly from chain storage, with no indexer and no API key, at the finalized
  block of **both Polkadot Asset Hub and the relay chain**, and the two are added. Since the 2025
  migration most DOT lives on Asset Hub — a wallet reading only the relay chain would show most people
  close to nothing. If either read fails, the balance shows as "could not read", never as half of it.
- DOT locked for staking or governance is included in the number; not all of it may be spendable.
  Both chains' servers can be changed in *Settings → Privacy*.
- **Not yet:** sending DOT.

### NEAR: receive and balance

- A NEAR account from the same phrase, at `m/44'/397'/0'` — the path NEAR's own seed-phrase library
  uses, checked against that library's test. It is an *implicit* account: the 64-character id is your
  public key, so it can receive without registering anything.
- The balance is read at final finality from a server you can change (the NEAR Foundation's RPC by
  default, or FastNEAR's). An account nobody has funded yet is a real zero. Large balances read
  correctly — NEAR counts in 10⁻²⁴ units, more digits than the wallet's number type holds directly.
- Named accounts (`you.near`) and NEAR staked with a pool are not shown.
- **Not yet:** sending NEAR.
- The four new balance readers (XRP, Stellar, Cosmos, NEAR) now treat a malformed server answer as
  "could not read" in every shape the tests throw at them, instead of relying on an outer catch.

### Cosmos Hub: receive and balance

- A Cosmos Hub (ATOM) address at `m/44'/118'/0'/0/0` — what Keplr, Leap and Ledger derive — checked
  against cosmjs's own wallet test, key and address.
- The balance is your **available** ATOM, read from a server you can change (PublicNode by default, or
  Keplr's). ATOM you have staked with a validator is not part of that number, and the wallet says so
  rather than let the figure look like everything you own.
- A pasted `cosmos1…` address is recognised and its checksum verified; an address for another Cosmos
  chain (`osmo1…` and the like) is not taken for a Hub one.
- **Not yet:** sending ATOM, staking, IBC.

### Fixed — a mistyped Cardano address could have been paid

- The Cardano send path decoded the destination without checking its bech32 checksum. One wrong
  character produced a different but structurally valid address — key hashes nobody holds — and a
  payment to it would have been accepted by the network and lost. The checksum is now verified before
  anything is built, and every single-character typo of a real address is refused in the tests.
- The address inspector now calls a mistyped `addr1…` address **invalid** instead of "unverified", and a
  testnet (`addr_test`) address is refused on mainnet.
- One shared Bech32 codec, checked against BIP-173's own test strings, replaces the two private copies
  the Cardano code carried.

### Stellar: receive and balance

- A Stellar (XLM) address from the same phrase, derived by SEP-0005 — the standard LOBSTR, Solar and
  Ledger follow — and checked against the three test vectors the SEP itself publishes.
- The balance comes from Horizon, on a server you can change (the Stellar Development Foundation's by
  default, or LOBSTR's). An address nobody has funded yet is a real zero: on Stellar an address only
  becomes an account once it receives the minimum balance. Anything else is "could not read".
- A pasted `G…` address is now recognised as Stellar, and its checksum catches a mistyped character.
- **Not yet:** sending XLM.

### XRP: receive and balance

- The wallet now has an XRP Ledger address, at `m/44'/144'/0'/0/0` — the path Xaman, Ledger and
  Trust Wallet use, so the same phrase finds these funds there. The key is checked against xrpl.js's
  own test and the address encoding against the example in XRPL's documentation, not against this
  wallet's output.
- The balance is read at the last **validated** ledger, never an open one that can still change. An
  address the ledger has never seen is shown as a real zero — on the XRP Ledger an address only
  becomes an account once it receives the network's reserve, which then stays locked. Any other
  failure shows as "could not read", not as zero.
- The server is yours to choose in *Settings → Privacy*: the XRPL Labs cluster by default, or
  Ripple's own, or any rippled or Clio server you run. It learns your XRP address, like every
  balance server learns what it is asked about; the network screen says so.
- **Not yet:** sending XRP. It stays off until a signed payment is checked byte for byte against the
  reference library, as every other coin's was.

### PSBT: check a payment somewhere else, or sign someone else's

- **Export.** On the Bitcoin review screen, *Export as PSBT* gives the exact unsigned transaction — as
  text to copy or a `.psbt` file — for reading in Sparrow or Electrum before you confirm, or for
  signing elsewhere. It names this wallet's key fingerprint and each coin's path (Taproot coins
  included, under the fields BIP-371 defines), and it reserves the change address as a real send
  would, so the change is found whichever wallet signs it.
- **Sign.** *Settings → Security → Sign a PSBT* reads base64, hex or a `.psbt` file and shows every
  input and output, which are yours, the fee when it can be known, and exactly what the transaction
  takes out of this wallet. Other people's inputs are allowed — PayJoin, CoinJoin and multi-party
  payments look like that — and are pointed out.
- The wallet signs **only coins its own scan found on-chain, at the value it read there**. A PSBT that
  misstates what one of your coins holds is refused; so is one that spends from your address a coin
  the wallet cannot see. That closes the known SegWit trick of lying about an input's amount to make a
  signer overpay the fee. The price: signing needs a synced wallet — this is not an air-gapped signer.
- A fully signed PSBT can be broadcast from the same card, through the same Tor/route check as a send.
- **Verify screen:** Bitcoin now exports two watch-only keys, SegWit and Taproot. The balance counts
  both, so a scanner given only the first would have reported less than the wallet shows.
- **Not yet:** a watch-only wallet with no seed on this machine. It is the same groundwork hardware
  wallets need, and will come with them.

### PayJoin: a payment that does not look like it came only from you

- Paste a `bitcoin:` payment link into Send and the address and amount fill themselves in. If the
  link offers PayJoin (BIP-78), the receiver is asked to add a coin of its own to the payment — so
  "every input belongs to the payer", the assumption most chain analysis starts from, is wrong about
  this transaction.
- The review says it before you confirm, with the most the receiver may take from your change toward
  the fee. Nothing beyond that is possible: the proposal is signed only after the full BIP-78 sender
  checklist passes, plus a separate check that your total cost did not rise past that number. The
  receiver can never redirect the payment — output substitution is always refused.
- If the receiver does not answer, or its answer fails any check, the payment is sent exactly as you
  reviewed it, and the result says which one happened.
- If even that fails to broadcast, the wallet says so **without** offering a retry: the receiver
  already holds a signed copy and may still broadcast it, and paying again could pay twice.
- Only for endpoints on HTTPS or a `.onion`, over its own Tor circuit when Tor is on. A link with a
  plaintext endpoint still pays; it just says PayJoin will not be used.
- **Limits:** sending only — the wallet cannot receive a PayJoin. Tested against a simulated receiver
  with real keys and full signature checks, not yet against a live one; make the first one small.

### A seed from a Taproot wallet is no longer shown as empty

- Bitcoin coins on `m/86'` (BIP-86, `bc1p…`) were invisible: the scan walked only the SegWit account,
  so a phrase restored from a Taproot wallet read as **0 BTC** while the coins sat on another branch
  of the same seed. BTC now walks both, with the same gap-limit and "an error is unknown, not empty"
  rules on each.
- Those coins can be spent — alone, or in one transaction with SegWit inputs, each signed from the
  path it was found on and checked against consensus rules before anything is broadcast. Fees are
  estimated per input type, so a Taproot input is not charged as a SegWit one.
- Change goes back to the branch the inputs came from, on that branch's own index counter. Sending
  a Taproot spend's change to a SegWit address would mark the recipient's output as yours to anyone
  running the usual heuristic.
- Restored Taproot history now shows in Activity next to the balance it explains.
- **What did not change:** receive addresses are still native SegWit. The wallet does not hand out
  `bc1p…` yet. **What it costs:** an empty Bitcoin wallet now asks the explorer about 80 addresses per
  scan instead of 40. Other chains are unchanged.

### Tokens can be sent, not just watched — ERC-20, TRC-20 and jettons

- The Send picker now lists every ERC-20 this wallet actually holds. Until now it could send native
  coins and exactly one token — USDT on Tron, hardcoded — so every other token was money you could
  see and not move.
- It routes on the **contract**, never the ticker: two contracts can call themselves USDC, and only
  one of them is the one you hold. The amount is scaled by the decimals that contract reports, and a
  token whose decimals were never read is **refused** rather than assumed to be 18 — a wrong guess
  there is off by a factor of a trillion.
- The token balance is read from the contract itself at quote time, not from a row that might be a
  minute old, and the review says plainly that the fee comes out of ETH rather than out of the token.
- Unsolicited airdrop tokens stay out of the picker. They remain visible in Holdings behind the spam
  fold; what they do not get is a promotion into the screen that moves money.
- **Tron tokens too.** USDT on Tron stops being a special case and becomes the TRC-20 whose
  contract the wallet already knew; every other TRC-20 you hold appears in the picker beside it,
  with the fee paid in TRX. That path also gained the exact-scaling refusal it never had — it
  used to multiply through `Math.Pow` and truncate, silently dropping the remainder of an
  over-precise amount.
- **Jettons on TON too.** A jetton moves by a message to your OWN jetton wallet — a separate
  contract that then credits the recipient's — so the destination of the message and the
  destination of the money are different addresses, and swapping them sends the tokens
  nowhere recoverable. The message body is pinned cell-hash-for-cell-hash against the
  reference `@ton/core` library, the way the wallet's TON transfers already were. About
  0.05 TON is attached for gas and partly returned; a jetton whose wallet contract the
  wallet does not know still says **Receive only** instead of offering a send it cannot make.
- SPL tokens on Solana are **not** included: their balances are not read yet, so there is
  nothing to send. Saying so beats a picker entry that does nothing.
- **Verify a first send with a small amount** — the encoding and the refusals are covered by tests,
  but no token transfer from this build has yet been confirmed on-chain with real funds.

### Releases are signed, without a signing key

- Every artifact **and** the checksum manifest now carry a build attestation: GitHub signs, keylessly
  through OIDC, a statement that these exact bytes came out of this repository's release workflow at
  a named commit, recorded in a public transparency log.

  ```bash
  gh attestation verify UmbrellaWallet-Setup-<version>.exe --repo thefear078/Phobia-Wallet
  ```

- A checksum only ever proved that a download matches the manifest on the release page — and whoever
  can replace the artifacts can replace the manifest beside them. This is the half that was missing.
  There is no signing key involved, which means there is no signing key for anybody to steal.
- Releases published before this have checksums only. An attestation cannot be added to a build after
  the fact, and a page claiming otherwise would be worth nothing.

### Check this wallet against something that is not this wallet

- **Settings → Security** exports a **watch-only key** for each UTXO chain. Paste it into an explorer
  you chose and it derives the same addresses and reports the same balance — or it does not, and that
  answer is worth more than our reassurance. It cannot spend a coin; it does reveal every address on
  that account, past and future, and the screen says so before it shows you anything.
- **[VERIFY_YOUR_WALLET.md](docs/VERIFY_YOUR_WALLET.md)** was a stub. It is now the actual guide: the
  balance from a third party, where the traffic really goes, the download, the build, who the wallet
  talks to — and a closing section on what none of it proves.

### Coin logos

- Bitcoin, Ethereum, Litecoin, Dogecoin, Bitcoin Cash, Monero, Solana, TRON, Polygon and BNB use a
  new, consistent icon set, and **Zcash finally has one** — it shipped as a supported chain drawing a
  letter glyph beside eleven real brand marks. A test now pins the logo registry to the files on
  disk, in both directions: a registration with no file renders an empty square, which is worse than
  the letter it replaced.

### The hidden wallet has a way in

- A BIP39 passphrase opens a **separate** wallet from the same recovery phrase, with its own
  addresses. The derivation, the balance scan and the spender all honoured one already — the unlock
  screen simply had no field to type it into, so the feature existed and nobody could reach it. It is
  there now, folded behind **Advanced** so the unlock screen does not advertise to somebody watching
  that hidden wallets are a thing this wallet does.

### Activity says which coins it is not reading

- The feed shows what this wallet did plus whatever history an explorer will give us. For a coin with
  no history reader — Dogecoin and transparent Zcash today — a transfer made anywhere else, or before
  this wallet existed, was simply absent, and an empty feed read as "nothing happened" when it meant
  "nobody asked". Those coins are now named above the list, computed from the capability catalog so
  the note cannot claim coverage the code does not have — or keep warning after one is wired up.
- The empty-state hint used to list the covered chains by name and had gone stale (BCH, SOL, TON and
  ADA all gained history since it was written). It now points at that computed note instead.

### Coin control on Bitcoin Cash

- There were three lists of "the UTXO chains" and they had drifted: the balance scan walked
  BTC/LTC/BCH/DOGE, the fee selector offered all four, and coin control — with the private-send
  checklist that reads it — quietly left Bitcoin Cash out. So on BCH the panel that lets you avoid
  linking your own addresses was missing, and the privacy checklist never mentioned linkage, on a
  chain where it is exactly as real as on Bitcoin. One list now.

### Where your requests are going, without asking

- A connection chip in the sidebar (and in the top/bottom nav): **TOR**, **PROXY**, **DIRECT** or
  **BLOCKED**, read from the live route rather than from a setting. Click it and you are in the
  screen that can change it.
- It turns amber for the state that looks like the good one: Tor switched on in Settings, Tor not
  actually carrying the traffic, every request going out in the clear. It reads the same state the
  send gate does, so the chip and a refused send can never tell different stories.

### The project's GitHub account is now `thefear078`

- Every link in the app, the docs, the installer and the release scripts follows it. GitHub redirects
  the old ones, which is exactly why a stale link survives unnoticed — it works, and it is wrong. A
  test now fails if one comes back.

### A password that opens a different wallet

- **Duress password** (Settings → Security). If you are ever made to unlock this wallet in front of
  somebody, the password you hand over works — a real wallet opens, with its own addresses and its own
  history — and it is not the one holding your money.
- The vault file is now the same two-slot shape for **every** wallet, whether a duress password is set
  or not: same size, unused slot full of random bytes, real slot in a random position. A file that
  only became two-slot when its owner asked for a decoy would announce, by its own size, that they had
  asked. Existing vaults are rewritten into that shape the first time their password opens them —
  verified to give back the identical seed before anything is replaced.
- The wallet will never tell you whether a duress password is set. That is the entire point, so
  Settings offers to set one and to remove one and reports neither state — and removing one leaves a
  file indistinguishable from one that never had it.
- What it does not do is printed beside it: it does not hide that other wallets exist on this
  computer, does nothing about somebody watching you type, and cannot help against a copy of the file
  taken before and after. Changing your vault password removes the decoy.
- The decoy is a fresh wallet with its own recovery phrase, shown once — a decoy with nothing in it is
  not convincing, and anything you put there is real money.

### What a send actually cost, said afterwards

- A short report under the send result: whether the node you broadcast to saw your IP, whether the
  kill-switch was armed, that the ledger keeps the amount and both addresses forever — and, when the
  spend drew on more than one of your addresses, **how many**, because "several" is exactly the
  vagueness that lets somebody assume it was two when it was nine.
- It credits what went right too (a single input, change to a fresh address, coins you picked
  yourself), and ends with the one nobody can fix: the person you paid knows you paid them.

### Privacy Radar states its limits

- Every signal behind the grade now carries what it does **not** do, directly underneath. "Tor is on"
  reads to most people as "I am anonymous"; what it means is that the servers being asked see an exit
  node instead of your address, and nothing at all about the addresses they were handed.

### Supply chain: the pins are checked against what upstream signed

- A SHA-256 written into this repository only ever agreed with itself. Both fetch scripts now verify
  the project's own **signed** sums file — Tor's detached signature, Monero's clearsigned hashes —
  against a pinned key fingerprint before trusting the hash, and release builds refuse to proceed
  when that check cannot run.
- **The Tor pin was already broken:** the pinned version had been pruned from the mirror, so a fresh
  clone got a 404 while the hash beside it belonged to a version that still exists. A repo check now
  keeps the scripts and THIRD_PARTY_NOTICES describing the same download.
- A published release can be re-checked against its own manifest at any time
  (`scripts/verify-published-release.sh`) — the workflow verifies before publishing; this verifies
  what the page serves afterwards.
- The README's coin table and the roadmap's matrix are now checked against the same source of truth
  the Send picker reads, like the coins document already was.

### Who published this build

- Settings → Guide gains **About this build**: version, publisher and copyright read from the
  assembly, the licence in one line, and links to the only official repository, releases and channel.
  The .exe's own properties and the installer now name **the fear** too, from one source.

### Proof

- The restore scenario runs end to end offline for BTC, LTC, BCH and DOGE: twenty addresses issued,
  payment on #15, local state deleted, then found **and spent** from the phrase alone — and the
  past-the-gap-limit case is pinned as the limit it is, rather than hidden.
- A CI job proves the kill-switch opens no socket at all, with the kill-switch off as the
  counter-proof, plus a scan for any HTTP client built outside the one place that wires it.
- 837 offline tests.

## [4.7.0] — you choose which server sees your addresses

Your keys never leave your device. That is true, and every wallet says it.

What almost none of them say is that a wallet still has to **ask somebody** what is on the chain — and
on a public chain, asking means handing over the address. Whoever answers can tie together every
address you ask about in one session. Tor hides your IP; it does not un-send an address.

This release is about that, and about three bugs found while looking into it.

### Who answers for your money

- **Every chain's server is now yours to choose** — Bitcoin, Litecoin, Bitcoin Cash, Dogecoin,
  Ethereum, Solana, TON, Tron, Cardano and Monero. Pick a different company, or point the wallet at a
  node you run (Settings → Privacy → Where each chain is read from).
- **Monero node selection.** It had one node compiled in — the same for every user, named nowhere in
  the interface, unchangeable. It now names the node, offers alternatives, and takes your own,
  including a `.onion`.
- **Two refusals, enforced rather than warned about.** A `.onion` node is never used without Tor and
  is **never silently swapped for a clearnet one**; a plain `http://` endpoint is refused outright,
  because choosing your own server *for privacy* and then sending addresses in clear would be worse
  than not choosing. Credentials in a URL are refused too — every hop along the way logs the URL.
- **Once you pick a server, there is no falling back to ours.** Rerouting your addresses to the
  default is exactly what choosing was meant to prevent. The wallet reports "unknown" and lets you
  decide.
- Removed `node.community.rino.io` from the shipped Monero nodes — it no longer resolves at all.

### Who this wallet talks to

- **A full list** in Settings → Privacy: every server, who runs it, why it is contacted, and what it
  learns — sorted so the ones handed your actual addresses come first. Four contact modes, because
  they are genuinely different exposures: automatic, on-demand, opt-in, and never-contacted (a link
  your browser follows, not the wallet).
- **It cannot go stale.** The build fails if a server appears in the code without appearing on that
  list, and fails the other way if the list names a host the code no longer uses.

### Private send, as one switch

- Tor, the kill-switch, waiting for bootstrap, narrowing inputs, a fresh change address — one switch
  instead of a checklist nobody remembers.
- Beside it, **what no switch can change**. Monero shows an empty to-do list and its limits all the
  same, because "nothing to turn on" must never read as "nothing to know".

### Fixed — money that was going missing from the display

- **Bitcoin Cash and Dogecoin were read one address deep.** Change from a send lands on an internal
  address by design, so after sending either coin the displayed balance dropped to whatever was left
  on the first address. The money was never at risk; the number was wrong, in the direction that makes
  people think they have lost funds. Both are now scanned across every address, like BTC and LTC.
- **A fresh receive address per payment** now works on BCH and DOGE too, which follows from the
  above: the wallet only offers an address it can also find and spend.
- **Bitcoin balances no longer fail when one public explorer rate-limits.** Esplora had a single base
  URL; Blockstream returning 429 left the wallet with no Bitcoin balance at all. It now tries another
  instance and stays there for the rest of the scan.
- **A failed Send preparation now says so on the Send screen.** It reported into the title bar, so
  pressing Review appeared to do nothing at all.
- **The balance cache no longer collapses the L2s.** ETH on mainnet, Arbitrum, Base, Optimism and
  Linea are five balances sharing one symbol at the same address; the cache keyed on symbol + address
  and threw on the unlock path.

### Coins

- **Jetton balances on TON**, including USD‑tether — how most people hold dollars on Telegram's chain,
  and something this wallet simply did not show. Tether on TON calls itself `USD₮`, which no price
  feed recognises, so a real dollar balance rendered as $0.
- **Linea** — send and receive. **zkSync Era** — balance only: a plain transfer there does not cost a
  flat 21,000 gas, so sending would strand the transaction, and the wallet says so instead.
- A balance the wallet can read but not spend now says **Receive only** rather than "Ready".
- USDT now exists on two chains under one symbol, so the Send screen pins each token's balance to the
  one chain it can actually be spent on.

### Fixed — "delete everything" did not

- **Your address book survived a wallet delete**, and it is stored in **plain text**. So did your
  private transaction notes, the count of addresses ever issued, and the price cache. A person
  deleting their wallet believes it is gone; what stayed behind was precisely the part naming who they
  were dealing with. All four are wiped now.
- The wiper is no longer maintained by hand: the build fails if the app writes a file under its data
  directory that the wiper does not handle, or that is not named as a deliberate exception (the
  bundled Tor client, which is a program rather than user data).
- The Danger Zone now states exactly what goes and what stays, in all six languages.

### Added — the rules, written down

- **[MANIFESTO.md](MANIFESTO.md)** — the twelve rules this wallet is held to, each one there because
  it was broken at least once, and an honest note on what following them costs.
- Three new sections in the in-app guide (English and Ukrainian): who answers for your money, who this
  wallet talks to, and what deleting everything actually deletes.

### Tests

- **731 offline tests**, up from 617. The suite no longer touches the public internet at all: it was
  quietly querying real explorers on every wallet it created and only looked fast because those calls
  were failing.
- Each run gets a throwaway data directory, and the classes that share process-wide state no longer
  run in parallel with each other — two tests had begun failing against unchanged code.

## [4.6.0] — history, privacy tools, safer backups & a friendlier Send

Rolls up the Bitcoin Cash / Zcash / L2 / swap work below, plus a wave of wallet, privacy and safety
features. Every path is covered by offline tests (**453 green**); newly-enabled live send paths should
still be checked with a small amount first.

### Wallet & Send

- **Bitcoin Cash transaction history** in the Activity feed (Haskoin), so BCH is now fully complete
  (receive + balance + send + swap + history).
- **Network-fee speed selector** on UTXO sends — Economy / Standard / Priority. Standard is byte-for-byte
  the old rate; every level stays inside the chain's safe fee band.
- **Enter send amounts in USD** — type a fiat amount and the coin amount fills in; the coin field stays
  the value that is actually signed.
- **Quick amount presets** — 25% / 50% beside the fee-aware Max.
- **Export transaction history to CSV** — local, read-only, RFC-4180 with a CSV-injection guard.
- **Sort the Holdings list** — by value, 24h change or name.

### Privacy & safety

- **Privacy Radar (per-send)** — a local, offline read of a spend's address-linkage and network privacy.
- **Privacy Radar (wallet-wide score)** at the top of the Security Center — a Tor-weighted grade with the
  single biggest privacy win named.
- **Address checker** (Settings → Privacy & Tor) — paste any address to see its network and whether the
  checksum is valid; fully local.
- **Sign & verify message** (Settings → Security) — prove control of your Ethereum address (EIP-191);
  a signature can never move funds.
- **Encrypted transaction notes** — private per-tx bookkeeping, encrypted at rest with a seed-derived key.

### Backups

- **Recovery-phrase backup confirmation** — after showing the 24 words, the wallet asks for three of them
  back (at random positions) before entering the workspace.
- **Tap-to-copy the recovery phrase** on both the create screen and Settings → Reveal phrase (clipboard
  auto-clears; the note still says paper is safest).

### Reliability

- **CI Tor bundle fix** — the pinned Tor was pruned upstream; bumped so the Windows release job builds.

## [Unreleased] — Bitcoin Cash (full), Zcash receive, Ethereum L2 sends, more swap pairs

New coins are added one at a time, receive + balance first; a coin's **send** is enabled only once its
signing path is proven by tests (the fund-safety rule). Every path here is covered by offline tests
(≈385 green); newly-enabled live send paths should still be checked with a small amount first.

### New coins

- **Bitcoin Cash (BCH) — send + receive + balance.** Real BIP44 CashAddr address (`m/44'/145'`), pinned
  to the standard test vector. **Sending is live**: a real UTXO spend over Haskoin (UTXOs, fee, broadcast)
  signed by the same proven spender as BTC/LTC/DOGE with NBitcoin's **SIGHASH_FORKID** — the FORKID
  signature and change path are pinned offline. Balance/UTXOs go through Haskoin (Blockchair's keyless
  tier IP-blacklists a busy caller). Verify a first BCH send with a small amount.
- **Zcash (ZEC) — transparent receive + balance.** Real transparent `t1…` address (`m/44'/133'`,
  Zcash's `0x1CB8` prefix). Honestly labelled the **public/transparent** side of Zcash — this is **not**
  a shielded z-address, and the privacy note says so. Pinned to a vector plus a non-circular proof that
  the t-addr encodes the same key-hash NBitcoin computes for that key. Balance is best-effort (Trezor
  Blockbook, Blockchair fallback). Send stays off (transparent spend path not yet wired).

### Sending

- **Ethereum L2 sends: Arbitrum, Base, Optimism.** Native **ETH** on the three major rollups is now
  sendable from the same 0x address as mainnet — same EIP-155 signing, only the chain id differs
  (pinned by tests, including that each chain id yields a distinct signature so a tx can't be replayed
  across chains). Balances on these networks already displayed; now they can be spent too.

### Swaps

- **More non-custodial swap targets (THORChain).** You can now receive **BCH, AVAX, BNB, and the
  stablecoins USDC/USDT** as swap outputs (delivered to your own address), on top of BTC/ETH/LTC/DOGE —
  paying from BTC/LTC/DOGE/ETH. Every asset id and address format was checked against the live THORChain
  API first (e.g. BCH must be the CashAddr *body*, and USDC/USDT arrive as ERC-20 on your Ethereum
  address). Still fully keyless and non-custodial; parsers pinned to real captured quotes.

## [4.5.0] — 2026-09-03 — DOGE send, more swaps, Security Center, asset pages

Real new sending and swapping, on-chain history for three more chains, privacy hardening, and three
new screens (Security Center, asset details, market overview). Every send/sign path is covered by offline tests (332 green); the live send and
swap paths on newly-enabled chains should still be checked with a small amount first.

### Sending & swaps

- **Dogecoin send.** DOGE is now spendable (it was receive-only). Real UTXO spend over BlockCypher —
  UTXO discovery, fee, and broadcast — signed by the same proven spender as BTC/LTC, then wired into
  the send flow. Offline signing is pinned in tests.
- **More cross-chain swaps.** The THORChain swap now works **from BTC, LTC, DOGE and ETH** (was
  BTC/LTC only) to any of BTC, ETH, LTC, DOGE — **12 pairs**. UTXO chains carry the swap memo as an
  OP_RETURN; **ETH** carries it as calldata of a `router.depositWithExpiry` call (the encoding is
  pinned to the router selector offline). Coins with no THORChain pool (SOL/TON/ADA/TRX/XMR) are
  honestly not offered — use an external venue under Discover.

### On-chain history

- **Transaction history for TON, ADA and SOL** (previously balance-only). TON via toncenter, ADA via
  Koios, SOL via the public Solana RPC (best-effort — the free RPC rate-limits). All read-only through
  the Tor-aware client; each parser is unit-tested against captured payloads.

### Scam control

- **Address-poisoning defence.** Before a send, the destination is checked against the addresses this
  wallet already knows — its own receive addresses, the address book and everyone it has paid. A
  destination that looks almost identical to one of them (same first and last characters, different
  middle) raises a red warning: that is the fingerprint of an address-poisoning scam, where the
  attacker seeds your history with a lookalike hoping you copy the wrong one. Sending to one of your
  own addresses is flagged too. It only ever warns — it never blocks a send and never touches the
  network. (`AddressSafetyInspector` in Core, 15 offline tests.)
- **Ethereum address checksum (EIP-55).** A mixed-case `0x…` address whose casing doesn't match its
  checksum has almost certainly been mistyped or swapped — a single altered character breaks it. Send now
  warns before it can be signed. All-lowercase / all-uppercase addresses carry no checksum and are accepted.
  (`EvmAddress` in Core, pinned to the standard's vectors, 14 offline tests.)
- **First-time recipient note.** Sending to an address you have never used before shows a quiet reminder to
  double-check it — only when the address is well-formed and you actually have contacts/history to be “new”
  against, so a brand-new wallet isn't nagged on every send.
- **Anonymity reminder on send.** If Tor is off (and the kill-switch isn't forcing it), the review step notes
  that the node you broadcast to would see your IP — with a nudge to turn Tor on.
- **Fix:** the auto-lock interval now shows in your language (“5 хв”) instead of English “5 minutes”.
- **Trusted-contact badge.** When the destination is a saved contact or an address you've paid before, Send
  shows a green confirmation (naming the contact) — so a trusted address reads as safe and the warnings stand
  out by contrast. Together the send screen now covers wrong-network, EIP-55, poisoning, own-address,
  first-time and trusted destinations.

### Fixed — amount fields (important)

- **A comma decimal could be read as ten times the amount.** Typing `0,5` in Send or Swap — normal in
  most of the languages this wallet ships in — was parsed as **5**, because .NET reads the comma as a
  group separator and never checks group sizes. The two-step review still showed the real figure
  before anything was signed, so nothing could be sent without it being on screen, but the field was
  wrong. All amount input now goes through one parser (`AmountInput`) whose rules are pinned by tests:
  a lone `.` or `,` is always the decimal point (so `1,234` is 1.234, never 1234 — ambiguity always
  errs towards the smaller amount), grouping has to actually look like grouping, spaces (including the
  non-breaking ones locale formatting uses) are ignored, and anything it cannot read confidently is
  refused instead of guessed at.
- **The wrong-network warning is now tested.** The shape check that warns when a destination does not
  look like an address on the selected chain moved into Core with a full matrix — every chain accepts
  its own address forms, rejects foreign ones, and stays silent where there is no rule.

### Privacy & security

- **Monero is now fail-closed like the clearnet kill-switch.** When Tor-only mode is on but Tor isn’t
  connected, the Monero node connection is refused rather than falling back to a direct connection that
  would expose your IP to the node.
- **Receive warns before you reuse an address.** When the address on screen already has on-chain
  history, Receive says so and offers a fresh one — handing the same address to two people lets anyone
  reading the ledger tie them together. The verdict is evidence-only: the wallet’s own scan state can
  prove an unused index offline, and if the explorer cannot be reached the screen says nothing rather
  than calling a used address “fresh”.
- **Activity feed is real events only.** UI-preference changes (theme, currency, layout…) are no longer
  logged, and legacy “Theme changed” rows are purged; repeated “Vault unlocked” rows collapse into one.

### Under the hood

- **A journey smoke suite** drives the wallet end to end through the same commands the buttons use:
  create → back up → lock → unlock → receive a real address → refuse a bad send → verify a backup.
  It is the safety net for the ongoing refactor below.
- **MainViewModel is being split up.** Send (with coin control), Swap, Activity/history, the market
  chart, the market overview, the asset page, the Security Center and the command palette now live in
  their own partial-class files — 6 100 lines down to 4 500 in the main file, with no behaviour change
  (it is still one type; only the files moved). All 332 offline tests stay green across the move.

### Interface — Kraken-style refresh

- **Dashboard widgets, tidied.** The four look-alike stat tiles became two distinct, useful modules — a live
  Top-movers list and an allocation bar — beside the balance card. Scrollbars are hidden everywhere (wheel still
  scrolls), the selected asset row is properly rounded, and the no-animation balance card is a clean gradient
  instead of a photo with bright edges.
- **Curated themes.** Trimmed 24 palettes to 14 visibly distinct ones (dropped near-duplicate blues, reds, golds
  and violets); kept Umbrella, the fear noir, signal red, OLED black, sunset, Uniswap, ocean, Binance gold,
  Telegram, WhiteBit lime, Bitcoin orange, Kraken, Nord and Dracula.
- **Settings, brought current.** Removed the avatar and banner pickers (nothing displayed them) and the static
  security bullet list (the live Security Center replaces it, reachable now from a shortcut in Settings); back
  buttons are plain text; the balance-card video hint no longer mentions a photo.
- **News** items are single clean cards; **market range** switches (1H…) refresh only the open coin, instantly.

- **Branded, scannable receive QR.** The QR now renders with rounded modules, styled finder eyes and the
  Umbrella mark in the centre (error-correction H, so the mark never breaks a scan — verified by decoding
  the rendered image). The developer “Advanced” path toggle was removed from the receive popup.
- **Fuller portfolio.** Live stat tiles (assets, 24h change, top mover, networks) sit beside the balance
  card so the dashboard reads full and balanced instead of a lone card over a list.
- **Uniswap-style Market chart.** The coin chart now opens as a clean line over a soft gradient area by
  default (candlesticks are one tap away), with 24h High/Low/Volume tiles beneath.
- **DEX-style Swap.** A stacked “You pay → You receive” widget with a circular flip button, replacing the
  two plain dropdowns.
- **Crisper coin icons** (real round logos, no redundant colour disc, no cropping) and **icons on the
  Discover hub cards**.
- **The “the fear” wordmark is now gold**, matching the gold-ghost mark; the app defaults to **English**
  on a fresh install (it used to follow the OS locale).

- **New the fear maker's mark:** the gold ghost, background removed, now sits beside “the fear” on the welcome screen.

- **Quick actions are now round, labelled keys.** Receive / Send / Swap / Buy / Market sit as accent
  discs with a word under each (they were unlabelled squares), so the primary things you do read at a
  glance and light up on hover.
- **Holdings are clean rows, not a spreadsheet.** The column-header table is gone; each coin is a card
  row — mark, name and ticker with a tinted 24h pill on the left, fiat value over the coin amount on
  the right — and the whole row opens that coin’s asset page.
- **Balance typography tightened** so the currency symbol, figure and cents sit on one clean baseline.
- **Every icon-only control has a spoken name** (roadmap §8.2): the sidebar rail, the lock button and
  the quick actions now carry an accessibility name, not just a tooltip — screen readers can address
  them, and so can UI tests.

### Interface

- **Icon-only sidebar.** A slim rail of grouped section icons (labels on hover), the launch logo as the
  top button, and a lock icon at the foot — no more text nav or footer blurb. The active section, the
  balance card, and the action icons all follow the **active theme’s** colour now (they used to be a
  fixed blue/violet that clashed with other themes).
- **Balance as a credit-card-sized card** (not stretched full width), with animated rain behind it by
  default and a toggle in Settings to swap in a still photo. The % change sits in a tinted pill.
- **Compact, icon-only quick actions**, a condensed scrollable assets list, and **click a coin** (the
  `›`) to open its chart.
- **Themes trimmed** to a tighter curated set (the noisy/duplicate ones were removed); the sidebar
  background is now just the theme colour, not a photo.
- **Security Center.** A new section that answers “what is actually protecting this wallet right
  now?” — Tor routing, the Tor-only kill-switch, your proxy, idle auto-lock, lock-on-minimize,
  clipboard auto-wipe, screen-capture blocking, address rotation, telemetry, backup and release
  verification. Every line is read from live settings, a protection that is off says so and offers the
  fix on the spot, and the “X of Y protections active” score counts only things you can switch on —
  it is never padded with facts.
- **Asset details page.** Click a coin in your holdings to get one screen for it: what you hold and
  what it is worth, the live price and 24h move, the address on this device, what this build can
  really do with that coin (read from the chain catalogue, so it cannot over-promise), the chain’s
  privacy note, and the movements that touched it. Receive / Send / Swap / chart are one click away,
  and an action only appears where there is a real derived address behind it.
- **Market overview and watchlist.** Top gainers, top losers and your starred coins sit above the
  market list. Both are computed from prices the wallet has already fetched — no new endpoint and no
  extra requests — and a coin with no live price is left out rather than shown as a flat 0%. The
  watchlist is a local list of tickers that never leaves the device.
- **The command palette is keyboard-complete.** Ctrl+K, then ↑/↓ to walk the results (they wrap) and
  Enter to run the highlighted one; the highlight follows the list as it scrolls.
- **The send and backup screens speak your language.** Every error and status message in the money
  flow — “unlock first”, “balance isn’t fully synced”, coin-control refusals, “prepare the transfer
  first”, and every backup verdict — is now translated in all six languages instead of being English
  only. A test scans the source so a hardcoded sentence cannot creep back into a money screen.
- The unlock screen’s “Advanced” passphrase field was removed (hidden-wallet passphrase entry is gone
  from unlock); the app/taskbar icon and in-app logos are unchanged.

## [4.4.0] — 2026-08-18 — premium redesign, hidden wallets, Tor kill-switch

A new look and two headline privacy features, on top of everything in 4.3.0 (which never shipped
publicly — its notes are kept below).

### Premium redesign

- **A whole new visual system.** Deep navy/graphite glass instead of flat black, big rounded cards
  (26px), the cyan→blue→violet Umbrella signature gradient on the primary actions, taller inputs,
  and a soft-glowing capsule for the active sidebar item. The default theme is now **Umbrella ·
  premium**; all 27 palettes inherit the new rounded-glass structure.
- **Animated intro.** A small centred splash window — the umbrella mark scaling and fading in over a
  breathing blue glow — plays first, then the wallet opens.
- **Dashboard.** The balance card carries the signature sweep; the quick actions get brand-coloured
  icons (receive violet · send blue · swap cyan · market green).
- The app/taskbar icon and the in-app logos are unchanged.

### Hidden wallets (BIP39 passphrase)

- **A passphrase field on unlock (behind “Advanced”).** Empty opens your normal wallet; any value
  opens a wholly separate **hidden wallet** from the same recovery phrase + vault password — for
  plausible deniability. The passphrase is never stored (that *is* the deniability), and a different
  passphrase simply opens a different wallet, so there's no “wrong” one.
- Built on an ambient-passphrase deriver shared by scanning and signing, so the shown, scanned and
  spent addresses can never disagree. Cardano (whose Icarus scheme can't honour a passphrase) is
  hidden in a passphrase wallet rather than leaking the base address. Pinned by tests including the
  canonical BIP39 “TREZOR” seed vector and a shown-address == signing-key check.

### Privacy

- **Tor-only kill-switch.** Settings → Privacy: fail closed — if Tor is off, still connecting or
  drops, the wallet refuses to touch clearnet instead of leaking your IP. Applies to every request.
- **Verify Tor.** A one-click check (via check.torproject.org, same route as balances) that proves
  your traffic really exits through Tor — or, with the kill-switch on and Tor off, that clearnet is
  blocked.

### Also

- Every remaining screen is now translated across all six languages; fiat amounts and dates follow
  the interface language's locale. Keyboard focus ring + Enter-to-submit; the Portfolio recent list
  shows real on-chain transactions.

## [4.3.0] — 2026-08-15 — full HD wallet, verifiable releases, honest support

The big one: Bitcoin & Litecoin are now a **real HD wallet**, releases are
**verifiable end-to-end**, and the app stops claiming what it can't do.

### Wallet core (BTC/LTC)

- **Multi-address HD wallet.** Balance and history are aggregated across *every*
  derived address (external + internal change), discovered by a gap-limit scan
  (20) — not just receive #0. A transient explorer error now shows "not fully
  synced" instead of a wrong, lower balance.
- **Spends across all addresses.** A transfer selects UTXOs from any owned
  address and signs each input with its own key; change returns to a **fresh
  internal address**, never a reused public one. The old key-#0-only signing
  path is gone.
- **"Generate new address" is back — safely.** Receiving on a rotated address is
  now sound because the wallet finds and spends it. Indices are persisted before
  an address is shown (fail-closed) so a crash can never lose a published one.
- Proven by an offline receive → sum → spend → change → restore integration
  test, plus a live smoke against the real explorer API.

### Trust & verification

- **Verify a backup (§6.5).** Settings → Backup → "Verify backup" decrypts a
  backup with your password and confirms it holds a valid recovery phrase — so
  you know it's restorable *before* you need it — without ever revealing the seed.
- **Verifiable releases.** CI asserts the release has exactly the expected
  artifacts and self-checks `SHA256SUMS.txt`; a version-consistency gate keeps
  VERSION, the installer, README and this changelog in lockstep.
- **Pinned, hash-verified Tor & Monero.** The bundled binaries are pinned to a
  version and verified against the projects' official signed hashes, failing the
  build on any mismatch. Recorded in `THIRD_PARTY_NOTICES.md`.

### Honesty

- **No coin is shown "Ready" unless it can actually send.** Dogecoin derives an
  address and syncs a balance but has no send path, so it is now shown as
  "Receive only" rather than as spendable.
- **Docs tell the truth.** The stale web-product docs (React/NestJS/Prisma) are
  archived; the desktop README no longer claims "version 1.7.0", a backend, or
  macOS.
- **Send offers only what it can send.** ADA and the EVM side-chains (BNB, MATIC,
  AVAX, FTM, CRO) were offered in the picker but rejected before signing; TON
  worked but was hidden. One capability set now drives both the picker and the
  guard, pinned by a test. A full per-network capability matrix (receive /
  balance / send / history / swap / tokens / maturity) is the single source of
  truth (`ChainCatalog`).

### Look & feel

- **New app icon** and **real round coin logos** for 21 assets (with a coloured
  glyph fallback).
- **Five-item navigation** — Wallet · Activity · Swap · Discover · Settings.
  Buy / P2P / Market / News moved into a **Discover** hub (external services
  labelled honestly); Receive/Send live under Wallet.
- **Connection status is always visible** in the sidebar (Tor / Direct /
  proxy), with a note that the blockchain is public either way.
- Quieter default motion, aligned button heights, a much fainter rain layer, and
  more of the UI localized across all six languages.

### Send — financial transparency (§4)

- **The review shows the full destination**, never truncated — you can verify
  every character, including long Monero addresses that were previously shortened
  and impossible to check.
- **Amount carries a live fiat estimate** (from the latest fetched prices), shown
  as you type and again in the review.
- **Total debit reads as its own line**, kept separate from the network fee, so
  what actually leaves your wallet is unambiguous.
- **Network-check-on-paste** — an advisory warning if a destination doesn't look
  like the selected network, before any funds move.
- **Local address book** — save, label and reuse destinations per asset. Stored
  on this device only; public addresses only, never keys.

### Receive — less technical noise (§5)

- **Previous addresses** stay listed and copyable, so funds sent to an earlier
  address are never orphaned.
- **Requested amount** folds into a standard BIP21 payment URI (BTC/LTC/DOGE) so
  the sender's wallet pre-fills it.
- **Explicit token-network warning** on USDT/USDC: only the shown network is safe.
- The derivation path moved behind an **Advanced** toggle.

### Activity — one merged feed (§6)

- **Transactions and Activity are now one screen.** Real on-chain history for your
  own addresses is merged with local events, deduped by explorer link.
- **Confirmation status per movement** — Confirmed / Pending / Failed. A broadcast
  send shows *Pending* until it settles; a failed broadcast shows *Failed* with a
  **Retry** that re-opens a pre-filled Send (never auto-broadcasts, so nothing can
  be sent twice).
- **Filters** by type, asset, status and date range, plus a **last-synced** stamp
  and an on-demand **Refresh**.

### Privacy & anonymity

- **Tor-only kill-switch (block clearnet).** A new Settings → Privacy toggle makes
  the wallet **fail closed**: with it on, any request that would go to clearnet is
  refused at the transport layer, so a Tor that is off, still connecting or dropped
  can never silently de-anonymise you. It covers every request the wallet makes
  (balances, prices, history, swap quotes, broadcasts) and is applied at startup
  before the first call. Turning it on also switches Tor on.
- **Clipboard auto-clear** already wipes a copied address after a delay you choose.
- Reminder of what was already true and stays true: bundled Tor, native Monero,
  screenshot-capture protection, read-only exchange links, and **zero telemetry**.

### Full localization & polish

- **Every screen is now translated** across all six languages (en/uk/ru/zh/es/de) —
  Discover/Buy, P2P & DEX, News, Market, NFT, Staking, the Portfolio overview and
  the onboarding/Swap/Watch/Exchange flows that were still partly English.
- **Fiat amounts and dates follow the interface language's locale** (e.g. `1 234,56`
  for uk/ru/de); crypto amounts stay in the universal `.` form.
- Keyboard focus ring + Enter-to-submit on unlock; screen-reader labels on icon-only
  buttons; the Swap review now matches Send's structured layout; the Portfolio
  "recent activity" rail includes real on-chain transactions.

> A small real-amount BTC/LTC send is still recommended as a smoke test before
> relying on rotated addresses. Authenticode code-signing awaits a certificate.

## [4.2.1] — 2026-08-15 (test build) — honesty fixes

- **Pulled the "Generate new address" button (#1).** It derived the next HD receive index, but the send
  path still signs only with key #0 — so any coins received on a rotated address would have been
  **unspendable**. Rather than ship a privacy feature that can strand funds, the button is removed until
  the wallet can scan and spend across every issued index (balance scan, per-address UTXO signing,
  internal change addresses, gap-limit restore). The derivation building blocks (`HdAddressDeriver`
  index support, `AddressIndexStore`) stay in the tree, tested, for that work.
- **Release checksums are now produced by the pipeline (#2).** `.github/workflows/release.yml` gained a
  `checksums` job that runs after the Windows + Linux builds, pulls every attached artifact and writes
  one `SHA256SUMS.txt` back onto the release — so verification isn't a manual afterthought. README now
  documents how to check it. (Authenticode code-signing still needs a certificate you provide.)

## [4.2.0] — 2026-08-15 (test build, superseded by 4.2.1)

- Address-privacy and release-checksum work that 4.2.1 corrects — see above. This build's
  "Generate new address" button could strand funds and its checksum file was attached by hand, not by
  the pipeline; do not use it.

## [4.1.0] — 2026-08-15 (test build) — honest self-custody cut

- **Removed Staking (#4)** and **NFT (#3)** from navigation — an APR list with no real staking action,
  and a preview-less NFT list, were misleading placeholders. Gone until they are genuinely useful.
- **Removed the desktop "Mobile mode" toggle (#2)** — it was a phone-shaped desktop, not a real mobile
  platform; a real mobile-first build comes before any Android claim. Previously-saved state is forced off.
- **Simplified the assets table (#1)** — dropped the Price column (it lives on the coins Market page)
  and made name/value more legible: Name · Amount · Value · 24h.
- 33/33 VM/registry/flow tests pass; full crypto suite green in chunks.

## [4.0.4] — 2026-08-15 (test build)

- **Selected-coin / single-coin wallets (#7)** — Settings → Wallets: choose which coins a wallet
  shows (tap coin chips; none = all). A wallet limited to one coin derives/shows only that coin.
- 141/141 tests pass across chunks (0 failures).

## [4.0.3] — 2026-08-15 (test build)

- **Staking is now dynamic (#3)** — personalised to what you hold: coins you own show first with an
  estimated yearly reward from their live value; coin badges added. Rebuilt on every balance refresh.
- 147/147 tests.

## [4.0.2] — 2026-08-15 (test build)

- **Connect removed from the menu (#5)** — the quick-action tile is now Swap; watch-address markup
  stays in code but is no longer in navigation.
- **More Ukrainian/RU/ZH/ES/DE coverage (#15/#2)** — Receive / Send / Buy / NFT / Staking descriptions
  now follow your language instead of staying English.
- **Toasts in more places (#8)** — opening an external venue/link now shows a top-centre toast.
- 147/147 tests.

## [4.0.1] — 2026-08-15 (test build)

- **Coin logos** — brand-coloured coin badges now show on **Market** and **Receive** rows too (matching
  Holdings), so every coin is recognisable at a glance. No external icon assets bundled.
- **Developer fee → your dedicated TRON/USDT wallet** (`TNvxWSh…`). Note: TRON send-path fee routing
  isn't enabled yet, so nothing is deducted on TRON until that's implemented and tested on-chain —
  the address is in place for when it is.
- 147/147 tests.

## [4.0.0] — 2026-08-15

### On-chain transaction history (new)
- The Transactions section now shows **real on-chain history for your own addresses** — including
  transactions made **before** you ever opened the wallet. Covers **TRX (native + USDT/TRC-20),
  Bitcoin, Ethereum and Litecoin**, via keyless public explorers, routed through Tor / your proxy
  like everything else. Merged with local activity and de-duplicated.

### Richer token pages
- Opening a coin shows a **24h High / Low / Volume** row (from the same Binance feed).
- **Optional market-data connector (CoinGecko)** — **off by default** so the privacy-first wallet
  contacts no third party unless you enable it (Settings → Privacy). When on, token pages also show
  **Market Cap, FDV and Volume**.

### Wallets
- **Colour-tag your wallets** — a colour ring on each wallet's badge + a swatch picker
  (Settings → Wallets), persisted.

### Stickers (yours) — all toggle with the other animations
- Welcome: greeting sticker beside the umbrella, **GhostPepe** (Anonymous), **encryption** (Your keys).
- **67** in NFT, **Recieve** on Receive, **Sending** on the send animation, **up/down** on the market chart.

### Security & privacy
- **Lock on minimize**, **hide balances by default**, custom SOCKS5 proxy, IPv4/IPv6 control,
  clipboard auto-clear (Settings → Security / Privacy). Re-verified vault (Argon2id + AES-256-GCM),
  screenshot blackout, KDF-parameter guard.

### Fixes
- Nav bar reappears on Top/Bottom layouts (regression) · green chart no longer draws a red line ·
  unlock screen vertically centred · quick-action tiles no longer clip · Activity events are separate
  cards · shorter top-centre toasts, now shown across all sections · new Telegram news logo ·
  removed the umbrella-logo glow.

### Still ahead (honest — each its own piece of work)
Full in-page swap widget + swap between **all** pairs (needs an aggregator), per-wallet single-coin
support, Telegram-gift NFTs (TON NFT API), SOL/DOGE history, real per-coin logos, and the
developer-fee routing decision. Being done deliberately, with your testing, not a blind mass rewrite.

### Verified
146/146 tests pass; smoke-launches clean (desktop + mobile). Updates never touch your data.

## [3.5.1] — 2026-08-15

### Market / token detail (toward the Uniswap token page)
- Opening a coin now shows a **24h stats row — High · Low · Volume** — beneath the chart, pulled
  from the same Binance feed the prices use (no new data source, no extra tracking, same Tor/proxy
  route). Converted to your display currency; volume shown compact (e.g. 4.6B).

> Market cap / FDV / TVL / 52-week range and an in-page swap widget need an external market-data
> service (e.g. CoinGecko/DeFiLlama) — that will land as an **optional, off-by-default** connector so
> the privacy-first default never calls a third party you didn't enable.

### Verified
139/139 tests pass; smoke-launch clean.

## [3.5.0] — 2026-08-15

### Mobile layout (toward a Uniswap-style phone UI)
- **Floating pill bottom nav** with five fixed slots (Portfolio · Receive · Send · Market · More) —
  no more horizontal scrolling. Overflow sections open in a **"More" bottom sheet**.
- The 330px side rail is **hidden on the phone layout**, so the content is a clean single column
  instead of a cramped, crooked split.

### UI fixes (from screenshots)
- **the fear logo** now sits beside the umbrella on the welcome screen (replacing the sticker).
- **Quick-action tiles no longer clip** long labels — icon + a bounded, ellipsised text column.
- **Activity events are separate rounded cards** with gaps, not rows crammed into one field.
- **Toasts are shorter** (≈2.2s notices / 3.5s errors), still top-centre.

### Security
- **Hide balances by default** (Settings → Security): every unlock starts with amounts hidden.

### P2P & DEX
- Added **SushiSwap** and **Raydium** (Solana) — both non-custodial. (We deliberately don't list
  sites we can't verify as safe/non-custodial.)

### Coin support (audit)
- Sending is wired for BTC, ETH (+BNB/Polygon/Avalanche/Fantom/Cronos & L2s), LTC, SOL, XMR, TRON,
  USDT-TRC20 and ADA, plus ERC-20/TRC-20 tokens; TON sending for imported TON wallets. DOGE and a
  few others are receive/balance-only for now.

### Verified
139/139 tests pass; smoke-launches clean in desktop and mobile layouts.

## [3.4.2] — 2026-08-15

### Desktop
- **Real phone-style mobile layout.** Mobile mode now shows a proper bottom **icon tab bar**
  (icons + labels, horizontally scrollable so every section stays reachable) instead of a narrowed
  desktop menu, and the quick actions wrap to 2×2. A soft themed **glow** now sits behind the
  the-fear logo on the welcome screen.
- **Clearer backup.** The recovery phrase and the (optional) Monero keys are now one card with a
  plain-language intro explaining that the 24-word phrase is the real backup and the Monero keys are
  an advanced extra most people never need.
- **Fixed the Activity spam.** The feed no longer records a "Sync · Public RPC · OK" row every 60
  seconds; the live status line already shows the last-updated time.

### Security & privacy
- **Lock on minimize** (Settings → Privacy): the vault locks the instant the window is minimized.
- Builds on 3.3's custom SOCKS5 proxy, IPv4/IPv6 control and clipboard auto-clear.

### P2P & DEX
- **More vetted non-custodial venues:** CoW Swap (MEV-protected), Matcha, Curve, Osmosis, plus
  Haveno (Monero P2P), Vexl (no-KYC BTC P2P) and LocalCoinSwap.

### Localization
- The welcome screen (buttons, trust cards, blurb) and several section headers now follow your
  language in all six locales. (Translation coverage continues to expand each release.)

### Verified
139/139 tests pass; app smoke-launches clean in both desktop and mobile layouts.

## [3.4.0] — 2026-08-14

### Desktop
- **Mobile layout on your PC.** Settings → Appearance → *Mobile layout*: the wallet renders as a
  phone-style app — a narrow centred column, a bottom tab bar, and a phone-sized window (430×900) —
  and switches straight back to the wide desktop layout when you turn it off. Your saved menu
  position is preserved across the switch (mobile mode force-docks the nav to the bottom without
  overwriting your preference).
- **Responsive quick actions.** The dashboard's action tiles now wrap to a 2×2 grid in the mobile
  layout instead of clipping four across, and "Prices & charts" is now localized in all six languages.

### Verified
139/139 tests pass; app smoke-launches clean. Anonymity/security model unchanged; updates preserve data.

## [3.3.0] — 2026-08-14

### Security & privacy
- **Security review + vault hardening.** A full pass over the crypto/storage layer. `UnlockAsync`
  now rejects out-of-range Argon2 parameters (memory 8 MiB–1 GiB, t 1–64, p 1–16) up front, so a
  tampered or foreign vault file can no longer stall/OOM the app on unlock. Re-verified: on-device
  Argon2id + AES-256-GCM vault, sign-then-`ZeroMemory` key handling, `SetWindowDisplayAffinity`
  screenshot/screen-share blackout while a seed or Monero key is on screen, and the `https://`-only
  external-link guard.
- **Custom SOCKS5 proxy.** Settings → Privacy routes every request through your own proxy (VPN,
  SSH tunnel, another Tor) instead of the bundled Tor. `host:port` or `socks5://host:port`; Tor and
  the custom proxy are mutually exclusive.
- **IPv4 / IPv6 control.** Force outbound (direct) connections onto one family, or leave it automatic.
- **Clipboard auto-clear.** Copied addresses are wiped from the clipboard after a chosen delay
  (off / 30s / 45s / 1m / 2m), and only if the clipboard still holds what the app put there.

### Localization
- Onboarding (create / import / unlock / restore / back-up), section titles and the holdings/market
  column headers are now localized across all six languages instead of hardcoded English.

### Installer
- Setup shows the licence, carries publisher/version metadata and support/update URLs, and on
  uninstall tells the user where their encrypted data is kept (and that it's deliberately preserved).

### Verified
139/139 tests pass (added a KDF-parameter-rejection test). Anonymity/security model unchanged;
updates still preserve all wallet data.

## [3.2.0] — 2026-08-09

### Desktop
- **Lock-screen background is yours.** Settings → Appearance → Lock screen: pick your own image for the
  unlock screen, revert to the bundled default, or turn it off entirely for a flat, plain lock screen.
- **Market opens instantly.** Prices are cached on this device and shown the moment the Market opens,
  instead of populating dash-by-dash over a few seconds; the live fetch then updates them in the
  background. (Same device-only cache approach as the portfolio totals.)

### Verified
138/138 tests pass. Anonymity/security model unchanged; updates still preserve all wallet data.

## [3.1.0] — 2026-08-09

### Desktop
- **Developer fee → your Solana address.** The 0.5% send fee (disclosed in the review, capped at 2%)
  now routes to `ABX24FdKZb6nyW6eiQ3bE5TdZUPdypG9P23AZeutRXL5` on SOL. Recipient addresses for
  TRON/USDT, Ethereum and TON are stored, but their send paths don't route a fee **yet** — no fee is
  taken on those chains until per-chain routing ships (a fund-critical change, coming next).
- **Fresh installs speak your language.** After a delete + re-download (or first run), the app now
  defaults to your **OS language** if it's translated (UK/RU/ZH/ES/DE), instead of always English.
- **the fear logo — with its blue background** again (as requested).
- **+13 display currencies** — CAD, AUD, CHF, BRL, KRW, MXN, ZAR, SEK, NOK, AED, SGD, HKD, KZT
  (23 total), all live via open.er-api.com.

### Verified
138/138 tests pass (incl. the updated developer-fee vector). Anonymity/security unchanged.

## [3.0.4] — 2026-08-09

### Desktop
- **Update-safety hardened.** The installer now explicitly excludes any `data` folder, so a new version
  can never overwrite your wallets, theme, linked addresses or history. (They already lived in a
  separate data folder — `%APPDATA%\UmbrellaWallet` for installs, `data/` beside the exe for portable —
  untouched by updates; this is a belt-and-braces guarantee.)
- **Brand logos finalized** from the supplied artwork in `docs/assets` (the fear mark + Telegram-channel
  icon), blue background removed.
- README refreshed: new logo, corrected theme count (27), ambient-motion options, and an explicit
  "updates keep your data" note.

## [3.0.3] — 2026-08-09

### Desktop
- **Much faster balances.** Account balances are now fetched **concurrently** instead of one after
  another, and the portfolio total shows right after the (fast) native pass — no more long wait before
  the sum appears on unlock or wallet-switch.
- **Instant totals (no $0 flash).** Balances are cached per wallet on this device, so switching or
  unlocking shows your last-known total immediately while the live refresh updates it in the background.
- **Centered notifications.** Errors and important notices now pop as a **toast at the top-center**
  (auto-hides), instead of only landing in the status bar.
- **Real brand logos.** The **the fear** mark and the **Telegram channel** icon now use the supplied
  artwork with the blue background removed (transparent).

### Verified
Anonymity/security unchanged (no accounts, no telemetry, keys local + encrypted, Tor optional). 138/138
tests pass.

## [3.0.2] — 2026-08-09

### Desktop
- **Settings fully translated.** The **Wallets** tab and the **Maintenance / Danger zone** cards were
  hardcoded English regardless of the chosen language — now every label, hint and button is localized
  (Ukrainian + others).
- **Clearer, more honest wording.** "Delete vault" → **"Erase from this PC"**, and the danger-zone text
  now spells out that this does **not** delete your on-chain wallet (a wallet lives on its recovery
  phrase and can't be deleted) — it only wipes this device's local copy, which your phrase restores.
- **Wallet switching from anywhere.** When the nav sits at the top or bottom, a **wallet switcher chip**
  (shows the active wallet, one tap to switch) now lives in the bar — no more digging into Settings.
- **Distinct theme names** — no two themes share a name/colour label anymore (27 themes).
- **New "Aurora glow" ambient animation** (opt-in) — two soft, slowly drifting glows behind the content,
  toggled independently of the rain and stickers in Settings → Appearance.

### Verified
Anonymity/security model unchanged: no accounts, no telemetry, keys encrypted locally (Argon2id +
AES-256-GCM), Tor optional, app password held only in memory. 138/138 tests pass.

## [3.0.1] — 2026-08-09

### Project
- **Desktop-only from here.** The web frontend and NestJS backend were removed from the repository —
  development is focused entirely on the native desktop apps (Windows & Linux now, **Android planned**).
  Your wallet was always self-custody and local-first, so nothing about it changes.
- **Official Telegram channel.** Added an in-app News card and link to **t.me/UmbrellaWallet** — the one
  official place for news, releases and contact. A News notice explains the web pause.
- README, docs index and CI updated for the desktop-only layout; added a GitHub Actions release workflow
  that builds the Windows installer/portable and the Linux tarball on their native runners.

## [3.0.0] — 2026-08-09

### Desktop
- **Import your Telegram / TON wallet.** Umbrella now understands the TON-native 24-word standard used
  by **Telegram Wallet, Tonkeeper and TON Space** — paste that phrase and it imports as a Toncoin wallet,
  showing the exact same TON address (and balance) those wallets display. The whole derivation
  (mnemonic → ed25519 seed → wallet v4R2 address) is pinned byte-for-byte against `@ton/crypto` +
  `@ton/ton`. You can receive and send TON from it.
- **Full Ukrainian (and RU/ZH) navigation.** Every menu item is now translated — Buy, Swap, P2P & DEX,
  NFTs, Staking and Transactions no longer sit in English next to the translated ones.
- **Individual animation toggles.** Turn the ambient rain and the animated stickers on or off
  independently in Settings → Appearance (under the master motion switch).
- **Six more themes** — Solana, Ethereum, Monero, Kraken, Nord and Dracula — bringing the total to 27.

### Verified
138/138 tests pass, including the TON reference vector, all BIP39/TON validation, every chain's address
derivation and signing, developer fees, and the multi-wallet / password flows.

## [2.8.8] — 2026-08-08

### Desktop
- **Fixed: couldn't create or import *any* wallet.** "Add wallet" locked the current wallet (wiping the
  app password) and then the create/import screen cleared the pre-filled password — leaving the password
  fields hidden with a "enter a vault password" error and no way forward, which blocked creating or
  importing anything. The app password is now retained across the add-lock and the create/import flow
  reuses it directly, so it can't be cleared out from under you. If the fields ever have no password to
  reuse, they simply show again.
- **Self-healing on startup.** If an add-wallet was interrupted before its seed was written, the app now
  switches to a wallet that actually has a vault (so you're never stranded on onboarding) and clears the
  leftover empty wallet.
- **Change password (Settings → Wallets).** Set a new app password; every wallet on your current password
  is re-encrypted so one password keeps unlocking them all.
- **Forgot your password?** The unlock screen now has a recovery path: enter the wallet's recovery phrase
  and a new password to restore access — the same phrase restores the same addresses and funds.
- Note: a truly password-less vault isn't offered, because it would leave your seed effectively
  unencrypted on disk. Use a simple password you write down, plus the new recovery path, instead.

## [2.8.7] — 2026-08-08

### Desktop
- **Import is far more forgiving, and tells you what's wrong.** A phrase from any BIP39 wallet — Kraken
  Wallet, MetaMask, Trust, Ledger, Exodus, Coinbase Wallet, etc. — now imports even if it was pasted
  with numbering ("1. word 2. word"), commas or line breaks (the words are extracted cleanly). If a
  single word is mistyped, the error names that exact word instead of a blanket "invalid". A short note
  on the import screen lists which wallets are compatible.
- **Clearer non-BIP39 message.** A valid-looking phrase that fails the checksum now explains it's likely
  from a non-BIP39 wallet (Telegram Wallet / Tonkeeper on TON), which can't be imported here — your
  funds stay safe in that wallet. (Native TON-wallet import is still planned separately.)

## [2.8.6] — 2026-08-08

### Desktop
- **Rain animation, properly fixed.** The previous pass still pulsed: it used a shared start-delay plus
  repeating durations, so the drops re-synchronised on a cycle and showed a recurring "wave" the longer
  it ran. Every drop now has a unique, non-repeating fall duration and a unique start height with no
  delay, so they scatter immediately and never line back up — steady, subtle rain at any runtime.

## [2.8.5] — 2026-08-08

### Desktop
- **One login password for every wallet.** Adding a wallet no longer asks for a separate password —
  it reuses your app password, and switching between wallets unlocks instantly instead of re-prompting.
  (If a wallet happens to use a different password, it still asks.) The password is held only in memory
  while unlocked and wiped on lock, same as the seed.
- **Clearer "invalid phrase" for TON/Telegram wallets.** Importing a recovery phrase from Telegram
  Wallet / Tonkeeper (TON) now explains *why* it's rejected: those wallets use the same wordlist but the
  TON mnemonic standard, which isn't BIP39 — so it can't be imported here, and your funds stay safe in
  that wallet. (Full TON-wallet import is planned as a separate, test-pinned feature.)
- **Fixed the rain animation.** The ambient streaks used to fall in three synchronised rows (they all
  shared one animation phase). They now have varied speeds and per-drop delays, so it reads as real rain,
  and travels the full height of a maximised window. Kept deliberately subtle.
- **Settings search.** A search box at the top of Settings finds any option by name or keyword and jumps
  straight to its pane.

## [2.8.4] — 2026-08-08

### Desktop
- **Multiple wallets (Binance-style).** Keep several independent wallets on this device and switch
  between them from **Settings → Wallets** (or the new **⇄ Wallets** button in the sidebar). Each wallet
  is its own encrypted seed with its own password; switching locks the current one and asks for the
  other's password. Add a new wallet (create or import), rename the active one, or remove another —
  the active wallet and the original "Main" seed file are protected from deletion.
  - Safety: the pre-existing wallet is always preserved and auto-registered as "Main"; a corrupt index
    can never lock you out (it falls back to the Main vault); a full data-wipe now also clears the
    wallet index, every additional vault and the activity log.
  - This ships **Stage 1** (independent wallets). Sub-accounts *within* one seed (one phrase, Account
    1/2/3 like MetaMask) are the next stage.

## [2.8.3] — 2026-08-08

### Desktop
- **Fixed: sidebar overflow.** On a shorter window the nav list ran into the footer, so *Settings*
  overlapped "Keys encrypted on this PC" and the Lock button. The nav list now scrolls inside its own
  area, and the status footer + Lock vault button stay pinned at the bottom at any window height.
- **New Buy section (fiat on-ramps).** Top up with a card or bank transfer via regulated on-ramps that
  deliver straight to your own address — **Onramper** (aggregator), MoonPay, Ramp, Transak, Banxa,
  Mercuryo and Guardarian. A 3-step "how it works" and one-tap copy of your receive address; Umbrella
  holds nothing and takes no fee.
- **NFTs — clearer provenance.** Added a "Where these come from" note (read-only from the Ethereum
  chain via a public explorer against your own 0x address; more chains on the roadmap).

## [2.8.1] — 2026-08-08

### Desktop
- **Responsive chart — nothing gets clipped.** The Market detail chart now scales to fit whatever
  width the window gives it (wrapped in a Viewbox), so on a narrow or restored-down window it shrinks
  to fit instead of having its price axis and right edge cut off, and it grows cleanly on a maximised
  one. The hover crosshair stays pixel-accurate at any scale.

## [2.8.0] — 2026-08-08

### Desktop
- **Pro-grade charts.** The Market detail chart now has an interactive **hover crosshair** with a
  floating price + time readout, a **Line ⇄ Candles** toggle, a soft **gradient area fill** under the
  line (fading in the up/down colour, Kraken/TradingView-style) and a **change-over-window badge**
  (first→last, e.g. `▲ 4.21% · 7D`).
- **New P2P & DEX section.** A curated directory of **non-custodial** ways to trade — the in-wallet
  THORChain swap up top, then on-chain DEXes (Uniswap, THORSwap, Jupiter, 1inch, PancakeSwap) and
  peer-to-peer escrow venues (Bisq, Hodl Hodl, RoboSats, Peach). Each shows its custody model and opens
  in your own browser; no custodial exchanges are listed, and Umbrella takes no fee and holds nothing.
- **Market search.** A live filter box matches by ticker or name, plus a one-tap refresh — the coin
  list stays fully live while you type.

## [2.7.0] — 2026-08-01

### Desktop
- **Watch-only linking now auto-detects the network** from the address you paste (a `T…` address is
  TRON, `bc1…` is Bitcoin, `0x…` is EVM, and so on), so a linked address is always tracked on the
  right chain instead of whatever the dropdown happened to show. (Connect tracks an *external* address
  read-only; it never changes your own receive addresses.)
- **Activity & transaction history now persist** across restarts (stored on this device only, never a
  server) with real timestamps — they no longer vanish when you close the wallet, and the Transactions
  section keeps your sends/swaps.
- **Danger zone expanded** beyond delete-wallet: *Clear history* (wipe the local activity/transaction
  log) and *Disconnect all* (remove every linked watch address and exchange) — both keep the vault and
  funds intact.
- **Eight branded themes**, each with real brand colours: Uniswap (exact `#FF007A` pink), Binance
  (gold), Bybit (amber), OKX (mono black/white), Telegram (blue), TON · Gram (blue), TRON (red),
  WhiteBit (green) and Bitcoin (orange) — 21 themes total.
- LICENSE and README updated: independent/experimental self-custody framing, a trademark &
  non-affiliation clause (the branded themes and coin names imply no endorsement), and a
  not-a-regulated-service / no-advice clause. Author: **the fear**.

## [2.6.0] — 2026-08-01

### Desktop
- **Display currency.** Settings → Appearance lets you show balances and prices in USD, EUR, UAH, RUB,
  GBP, CNY, JPY, PLN, TRY or INR — the total, holdings, breakdown and market all convert (USD→currency
  rate via a keyless API, routed through Tor when on). Coins are unchanged; only how their value reads.
- **Transactions section + Activity filters.** A dedicated Transactions view lists money movements
  (sends, receives, swaps) with a copy-explorer-link on each; the Activity feed gains a filter
  (All / Transactions / Connections / Settings / System).
- **Market fixed + fuller.** Prices now come from Binance first (CoinGecko's free tier was rate-limiting
  and blanking every row), with CoinGecko filling only what Binance lacks — so BNB/MATIC/AVAX/FTM/LINK/
  UNI/XRP/DOT/BCH/USDC all price and chart. Market-only coins (XRP/DOT/BCH) now say so honestly instead
  of claiming a wallet address.
- **Two more themes** — Uniswap (magenta-pink) and Ocean (teal) — bringing the palette to 13.

## [2.5.0] — 2026-08-01

### Coins — sending on every EVM chain
- **Send native BNB, MATIC, AVAX, FTM and CRO**, not just Ethereum. The wallet already showed these
  balances (same 0x address); now it signs and broadcasts their transfers too, reusing the exact
  EIP-155 signer that is pinned byte-for-byte to the official test vector — only the chain id, RPC and
  explorer differ. Nonce, gas price and the balance check come from each chain's public RPCs (with
  fallbacks), and everything routes through the bundled Tor when it is on. So a MetaMask-imported
  wallet can now spend across Ethereum, BSC, Polygon, Avalanche, Fantom and Cronos from one place.
- The full 24h portfolio change now shows in the overview ring; Recent Activity, Market (12 more
  popular coins), News and the Guide were all filled in.

## [2.4.0] — 2026-08-01

### Desktop
- **All tokens now show, not just USDT.** Every TRC-20 token on TRON and every ERC-20 token on
  Ethereum (via Koios-style public APIs / Blockscout, no keys) appears in Holdings — reward tokens,
  other stablecoins, any token — which is what most "my balance is missing" reports actually were.
  Unpriced tokens show their real amount at $0 rather than an invented price.
- **Many more coins.** Every major EVM network at the same 0x address as Ethereum — native BNB (BSC),
  MATIC (Polygon), AVAX (Avalanche), FTM (Fantom), CRO (Cronos), plus ETH on the Arbitrum, Optimism
  and Base L2s — queried in parallel. Combined with the automatic ERC-20 / TRC-20 token display, a
  MetaMask-imported wallet now shows essentially everything it holds.
- **Portfolio-overview ring breakdown.** The right-rail ring now shows what the balance is made of:
  a proportional bar plus a per-asset legend (symbol · share · value), top assets with the rest
  folded into "Other".
- **Hide-balance now hides everything.** Masking the balance blanks every money figure — the overview
  ring, the breakdown values and each Holdings row's amount + value — not just the top total (the
  public market price stays visible).
- **NFTs** — ERC-721 / ERC-1155 collections at your Ethereum address are listed (names + counts;
  no images are fetched, so it never leaks your IP).
- **Staking** — the stakeable coins you hold keys for, with each network's typical (approximate)
  reward and how staking is done.
- The Windows app now ships as **`Umbrella.exe`**.

### Coins — Cardano (ADA) sending
- **Real ADA sending.** Cardano payment transactions are now built, signed and broadcast on-device:
  the CBOR transaction body, the BIP32-Ed25519 signature (extended-key ed25519, implemented from the
  group operations) and the assembled signed transaction are all pinned **byte-for-byte** against
  Emurgo's cardano-serialization-lib for a fixed key and transaction, so a single wrong byte fails the
  tests before any ADA can move. UTXOs, the chain tip (TTL) and submission go through Koios; fee and
  change are computed from the real signed-tx size, change returns to the sender. ADA is now fully
  supported (receive + balance + send) — Monero alone remains receive-only.
- Fixed a latent guard that blocked confirming TRON / USDT (TRC-20) sends.

## [2.3.0] — 2026-07-31

### Desktop
- **In-wallet swaps (THORChain).** New Swap section for decentralised, non-custodial cross-chain
  swaps — no account, no API key, no KYC. The source coin is sent to a THORChain inbound vault with a
  signed OP_RETURN memo, and the network delivers the target coin to the wallet's own receive address;
  funds are never held by a third party. Pay from BTC/LTC, receive BTC/ETH/LTC/DOGE. Live quote (rate,
  fee, slippage, ETA, expiry) reviewed before sending, with a fresh re-quote and a rate-moved guard at
  confirm time. Quote parser pinned to real THORChain responses; the OP_RETURN memo path is tested.

## [2.2.3] — 2026-07-31

### Security (desktop — fund-critical)
- **TON address checksum now verified.** `ParseFriendlyAddress` decoded the 36-byte address but
  ignored its trailing CRC-16 — a mistyped recipient that still decoded with a valid tag would have
  been accepted and funds sent to the wrong account. The checksum is now enforced (mistyped/corrupted
  addresses are rejected before a send). Regression-tested.
- **BoC parser hardened.** `TonCell.FromBoc` now bounds-checks every read and validates all counts and
  ref/root indices, so malformed or truncated cell bytes fail with a clean error instead of an
  IndexOutOfRange / overflow / out-of-memory crash. Covered by a new deterministic fuzz harness
  (120k random + mutated inputs across the address, BoC and base58 parsers).

### Security (tooling — whole repo)
- Fixed a high-severity web dependency advisory (postcss path-traversal, GHSA-r28c-9q8g-f849) and
  pinned patched versions of two vulnerable test-only .NET transitives.
- Added CI security gates: CodeQL SAST (C# + JS/TS), Dependabot (npm + NuGet + Actions), secret
  scanning (gitleaks), PR dependency review, and enforced npm-audit / NuGet-vulnerable gates.

## [2.2.2] — 2026-07-31

### Desktop
- Full wallet + data deletion (Danger zone); Tor/Monero bundles preserved.
- Settings text overflow fix; localized delete confirmation keyword.

## [2.2.1] — 2026-07-31

### Desktop
- Delete-vault keyword localized; settings layout overflow fixed.
- README header refresh.

## [2.2.0] — 2026-07-31

A large desktop pass over 2.1.x, consolidated.

### Desktop
- **Real TON sending** — wallet v4R2 transfers, pinned byte-for-byte against `@ton/ton`.
- **Live candlestick market** — real OHLC candles from Binance klines, timeframes 1H–1Y; prices
  and 24h change from CoinGecko. No mock data.
- **Editorial monochrome redesign** — cinematic hero, right-hand dashboard rail (overview ring,
  activity, market), floating price-ticker dock, coin-symbol badges, glassy hover motion + parallax.
- **Profile customization** — name, avatar, banner, and sidebar / lock-screen backgrounds, all
  picked from your own image files (fixed: file dialogs were never wired, so uploads and backup were
  silently dead).
- **NFTs / Staking** sections (in-development pages); configurable auto-lock; **11 themes** whose
  accent now drives the buttons; a localized guide (full Ukrainian) and a detailed
  Cybersecurity / Danger-zone settings pass.
- **Linux** build from the same codebase.

### Coins
- Send: BTC, ETH, LTC, SOL, **TON**, TRON, USDT (TRC-20), XMR. Receive + balance: ADA (send next).

## [2.1.4] — 2026-07-30

### Desktop
- **Themes restyle the buttons**, not just the colours — the primary CTA takes each theme's accent
  with an auto-contrast label, and quick-action tiles glow in the accent on hover.
- **Linux build** — shipped from the same codebase as Windows (identical features, themes and
  bundled Tor/Monero), as a `linux-x64` tarball.

### Notes
- The mobile experience is the responsive web app / Telegram mini-app; there is no separate native
  Android build in this repo.

## [2.1.3] — 2026-07-30

### Desktop
- **Chrome removed** — the top title-bar panel and the bottom status bar are gone; the window is
  all content. It still drags, and the native min/max/close remain. Status/errors show on the
  unlock form and the send review step.
- **Themes re-skinned** — every non-primary palette now matches the app's mood (Blue → electric-cyan
  glass, Green → neon mint, Gradient → vivid violet, Slate → teal cyber), keeping the red editorial
  primary and the animations untouched.

## [2.1.2] — 2026-07-30

### Desktop
- **Editorial red-orange "the fear" theme** — the primary look is now a neutral-charcoal noir
  with a single hot red-orange accent, matching the reference posters (was violet).
- **Coin-symbol badges** — token badges show each coin's own currency mark (₿ Ξ Ł Ð ₳ ₮ ◎ ◈ …)
  instead of the 3-letter ticker, in a symbol-capable font (no external icon set).
- **Localized guide** — the in-app documentation now follows the wallet's language; fully
  translated to Ukrainian, English as the base/fallback.

### Web
- Coin-symbol badges; brand accent moved from violet to the same red-orange for parity.

## [2.1.1] — 2026-07-30

### Desktop
- **Configurable auto-lock** — Settings → Security lets you set the idle time (1/5/15/30/60 min)
  or turn auto-lock off entirely, instead of a fixed 5-minute delay.
- **Wallet name** — name this wallet in Settings → Appearance; it shows in the top bar (a light
  wallet "profile"), stored only on-device.
- **Tidier top bar** — dropped the "local vault" label; editorial mono wallet name + live lock
  status.
- **Ember theme** — a red editorial look matching the reference posters.
- **News** — 2.1 notes added; **Guide** — new "Personalise and auto-lock" section.

## [2.1.0] — 2026-07-30

### Desktop
- **Real TON sending** — wallet v4R2 transfers are built, ed25519-signed and broadcast on-device.
  The transaction construction is pinned byte-for-byte against the reference `@ton/ton` library
  (order-cell hash, signing-message hash and the signatures all match); the first send from a
  fresh wallet also deploys it in the same transaction. TON is now fully supported (receive +
  balance + send); Cardano stays receive-only.
- **Glassier, rounder UI** — buttons and tiles gain a top-edge sheen and larger radii; cards round
  further with a faint inset highlight.
- **Ambient rain** — a faint "fear" rain drifts over the window, gated by the motion toggle.

### Web
- **Bolder, more thematic home** — full-colour coin badges with a glow, a shared brand-violet accent
  (section bars, active states, hero glow), and a larger hero.
- **Glassy, rounder UI with ambient rain** to match the desktop.

## [2.0.0] — 2026-07-28

### Desktop
- **Real TON and Cardano (ADA) receive addresses** — wallet v4R2 (TON) and Icarus/CIP-1852 (ADA),
  each verified byte-for-byte against the reference libraries (tonweb, cardano-serialization-lib).
- **Live TON + ADA balances** (toncenter / Koios).
- **Developer fee baked in** (0.5%, obfuscated recipient) — the config UI was removed; the fee is
  still disclosed before confirm. Routed on-chain for BTC/LTC/XMR/SOL.
- **New black low-poly app icon** (replaces the purple one), **bolder primary buttons**.
- **Activity section** finished; **in-app update check** (manual, Tor-aware); **status-bar version**
  now read from the assembly.

### Web
- **Self-hosted fonts** — no request to Google or any other font host.
- Removed the `/admin` route; fee percentage is baked.

### Contracts
- `FeeSplitter.sol` — one-transaction ETH fee batcher (recipient baked in; awaiting deploy).

## [1.8.0] — 2026-07-28

### Desktop
- TON (wallet v4R2) and Cardano (ADA) receive addresses
- Activity section completed
- In-app update check (manual, Tor-aware)
- Real app version in status bar
- Windows portable build

### Web
- News section
- Self-hosted fonts (no Google CDN)
- Exchange rate improvements

### Contracts
- FeeSplitter utility for efficient ETH forwarding
## [1.7.0] — 2026-07-23

### Desktop
- Monero and Tor startup reliability
- Encrypted backup export
- Panel placement fixes
- Four additional colour themes

### Web & API
- Market rates aggregator (CoinGecko + Binance fallback)
- Tor / privacy mode with IP redaction on backend
- Security hardening (Helmet, rate limiting, log scrubbing)
- Monero view-only derivation, multi-chain balances via public RPCs

## [1.6.0] — 2026-07-22

### Desktop
- Exchange-style candle charts
- Vector tile icons for coin list
- QR receive scrim fix (no white flash)

## [1.5.1] — 2026-07-22

### Desktop
- Fix: the fear brand mark no longer carries a white background

## [1.5.0] — 2026-07-22

### Desktop
- Six colour themes
- Searchable language picker
- Real market charts
- Nine exchange connectors (read-only API keys)

## [1.4.0] — 2026-07-21

### Desktop
- Exchange account linking (Binance, Bybit, OKX, Kraken, KuCoin, Gate.io, MEXC, Bitget, Telegram CryptoBot)
- Improved buttons and dropdown controls

## [1.3.0] — 2026-07-21

### Desktop
- Linked wallets counter on portfolio
- QR code popup for receive
- Six interface languages

## [1.2.0] — 2026-07-20

### Desktop
- USDT (TRC-20) and TRX sending
- Wallet data stored off the system drive (user-chosen path)
- Brand logo restored in title bar

## [1.1.0] — 2026-07-20

### Desktop
- Monero as a full coin (receive, send, balance via local `monero-wallet-rpc`)
- Telegram sticker animations in onboarding

## [1.0.2] — 2026-07-19

### Desktop
- Fix clipping on small window sizes
- Settings panes layout
- Glass-style UI polish

## [1.0.1] — 2026-07-19

### Desktop
- the fear branding
- Network labels on receive addresses
- Chain pickers and layout fixes

## [1.0.0] — 2026-07-18

### Desktop (initial release)
- Native Avalonia wallet for Windows
- BIP39 24-word seed generation and import
- Argon2id + AES-256-GCM encrypted local vault
- BTC, ETH, SOL, TRX, LTC, DOGE receive addresses
- Built-in Tor routing
- Real ETH and BTC send
- Watch-only address tracking
- Live market prices from CoinGecko

### Web (companion)
- React + NestJS stack
- Non-custodial browser wallet shell
- P2P marketplace, exchange view, portfolio stats

---






