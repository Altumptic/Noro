# Wallets and settings

<!-- TOC -->
- [The home screen](#the-home-screen)
- [Several wallets](#several-wallets)
- [Removing and restoring a wallet](#removing-and-restoring-a-wallet)
- [Finding a setting](#finding-a-setting)
- [The interface](#the-interface)
- [Security switches](#security-switches)
- [Privacy switches](#privacy-switches)
- [Backup and updates](#backup-and-updates)
<!-- /TOC -->

---

## The home screen

<p align="center"><img src="../assets/noro-desktop-wallet.png" width="80%" alt="The home screen, with a demonstration wallet"/></p>

- **The balance** is the whole wallet, with its move over a day. The eye beside it turns every figure into dots.
- **Receive, Send, Swap, Buy** sit next to it.
- **Tokens** — biggest first, one card each; press one for its page. Coins at zero fold behind one button, and
  unsolicited airdrop tokens (a common scam) behind another, with a warning.
- **Market**, on a wide window: prices of the main coins; press one for its chart.
- **The menu** on the left has the account switcher at the top, and the connection chip (TOR, PROXY or DIRECT)
  and the lock at the bottom. **Ctrl+K** searches the wallet, **Ctrl+L** locks it.

## Several wallets

A wallet is one recovery phrase. You can keep several side by side — a savings wallet, a daily one,
one imported from another app — each in its own encrypted vault on this computer.

- **Add:** Settings → Wallets → *Add another wallet* — create a new phrase or import one. A new wallet
  reuses the password you already use, so switching needs no typing.
- **Switch:** the wallet card at the top of the side menu, **Ctrl+Shift+W** for the next one, or
  Settings → Wallets → *Switch*.
- **Every wallet's balance:** Settings → Wallets → *Show every wallet's balance* lists each wallet's
  figure and their sum. A wallet that is not open is read in the background; one never read shows "—",
  not a made-up zero.
- **Name, colour and coins:** rename the open wallet, give it a colour, and choose which coins it shows.
  A wallet the app named itself ("Wallet 2") reads in your language.

## Removing and restoring a wallet

**Remove** takes two presses: the first turns the button into *Confirm removal* for six seconds, the
second takes the wallet out of the list. Its encrypted vault is **kept** on this computer under
**Removed wallets** (Settings → Wallets), where **Restore** puts it back — it opens with its own
password, as before. Only a full data wipe deletes a removed wallet's vault.

## Finding a setting

The search box at the top of Settings looks through **everything the Settings screens say** — every
title, switch and hint — in your language and in English, plus everyday words (seed, proxy, тема…).
Pick a result: its tab opens and the page scrolls to the card, which lights up for a moment.

## The interface

Settings → **Appearance**:

- **Language** (English, Українська, Русский, 中文, Español, Deutsch) and **display currency**.
- **Theme** — Noro by default, plus Paper, Snow, Sand, Sage, Ink, Graphite and Midnight, and five accent colours; it switches at once.
- **Interface:**
  - **"Back to top" button** — a round button that fades in at the bottom right once a page is scrolled
    far down; one click glides back up. Turn it off here.
  - **Closed notes** — the explanations on Swap, Buy crypto, History, Staking and Connect close with ✕.
    *Show again* brings every closed note back.
- **Motion** — animations, stickers and light effects, each on its own switch.
- **Lock screen**, **profile** and **sidebar** look.

## Security switches

Settings → **Security**:

- **Auto-lock** after a chosen idle time; **lock on minimise** (Privacy tab).
- **Hide balances by default.**
- **Password before every send** — on by default. Staking actions ask for it too. Switching it off
  takes the password; switching it on does not.
- **Security Center** — what is actually protecting the wallet right now, and one button for the
  recommended protection.
- **Duress password** — a second password that opens a decoy wallet.
- **Panic password** — typed on the unlock screen instead of your password, it erases every wallet this
  app keeps on the device and the app opens as if freshly installed; your recovery phrase restores
  everything. It cannot be a password that opens a wallet here, and the wallet never says whether one
  is set. Set it only once your phrase is written down.
- **PSBT** — review and sign Bitcoin transactions prepared elsewhere (hardware-wallet workflows).
- **Sign / verify a message.**

## Privacy switches

Settings → **Privacy**:

- **Tor** — the bundled Tor client; **Tor-only** refuses any request that cannot go through Tor.
- **Custom proxy** (SOCKS5), **IP version**, **which server each network is read from**, **Monero node**.
- **Who this wallet talks to** — every server, why, and what it learns.

## Backup and updates

- Settings → **Backup**: save an encrypted backup file and **check** it with its password; reveal the
  recovery phrase (password required, screen capture blocked while it is shown).
- **The backup file holds every wallet in your list**, each opening with its own password. Restoring replaces
  the first wallet (the old one is kept aside) and adds the others; names, colours and coin lists are not in
  the file, and removed wallets are not either. Keep each wallet's recovery phrase on paper all the same.
- Settings → **Backup** → **Check the phrase you wrote down**: type the words from your paper and the
  wallet says whether they restore this wallet, or which word positions are wrong — without ever
  showing the phrase.
- Settings → **Backup** → **Practise a recovery**: a practice wallet with nothing in it, twelve words to write
  down, and a try at bringing it back from paper. Your own wallet is not touched and no network is needed.
- Settings → Appearance → **Updates**: the wallet looks for a new release by itself and downloads it
  only if the release's checksum list carries the project's signature; it keeps the file only if it
  matches that list and GitHub's own digest (and, on Windows, carries the project's code signature).
  Installing is always your click.

---

📖 [User guides](README.md) · [Documentation Index](../INDEX.md)
