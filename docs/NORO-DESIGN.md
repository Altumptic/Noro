# Noro — design system

Noro is the product name of the wallet that was called Phobia Wallet (Umbrella Wallet before 4.10.0). It is made by
[Altumptic](https://altumptic.com). This page is the source of truth for how it looks and behaves. The structure and
feel follow the pattern of the best-known multi-chain wallets (a big balance, round action buttons, token cards, a
bottom menu); the brand, the colours, the type, the logo, the token marks and the texts are Noro's own.

## What stayed, on purpose

Renaming the screens does not rename what existing installs depend on. These stay as they were:

| Kept | Why |
| --- | --- |
| Data folder and `Umbrella.Wallet.*` namespaces | Wallets, backups and settings of installed copies stay where they are. |
| Android package id and version-code rule | A phone installs a new version over the old one only if both match. |
| Release file names `PhobiaWallet-*`, the signed `SHA256SUMS-*.txt` lists | Installed copies look for these names when they update. |
| The Windows code-signing certificate subject and its pinned thumbprint | The updater checks it; changing it needs a coordinated release. |
| The updater reads `Altumptic/Phobia-Wallet` | The repository is `Altumptic/Noro` now and GitHub redirects the old address. No other repository may ever take the old name. |

## Colour (dark theme, the default)

| Role | Value |
| --- | --- |
| Page | `#14161B` |
| Cards and buttons | `#1F2229` |
| Nested surface, hover | `#2A2E37` |
| Divider | `#23262E` |
| Text | `#F3F4F6` |
| Secondary text | `#9AA1AD` |
| Inactive icons | `#7C8390` |
| Main action | `#136FE4` with white text (4.7:1); hover `#0F62CC`, pill buttons 54 px high |
| Active tab, links | `#7DB6FF`, soft background `rgba(125,182,255,0.16)` |
| Gain | `#4FD18B` on `rgba(79,209,139,0.14)` |
| Loss | `#FF8A70` |
| Warning | `#FFA05A` on `rgba(255,160,90,0.16)` |

Every text colour reads at 4.5:1 or better on the page and on a card; a test (`ThemingTests`) checks it. The light
themes (Paper, Snow, Sand, Sage) and the other dark ones stay available in Settings → Appearance.

## Type

Balances, sums, prices and section headings: **Source Serif 4** SemiBold (SIL OFL 1.1, bundled in
`Assets/fonts` with its licence). Everything else: **Inter**. Both have Cyrillic.

## Shape

Cards 16 px · action buttons 16 px · selectors and the account chip 20 px · pills 27 px · phone frame 40 px.
Tap targets are at least 44 px.

## Logo and token marks

The mark is two leaves and a crystal on blue (`brand/noro*.svg`; blue, dark and indigo variants). It is the app
icon, and stands for Noro only: an account has its own avatar (`Controls/WalletAvatar`).

A coin is shown with its logo, in one flat style (`Controls/CoinMark`). A logo says what a thing is, and a token's
ticker is only text its maker chose, so a token gets a logo, like a price, only when its contract is one the wallet
knows (`Core/Safety/TokenIdentity`). Everything else is its ticker on a coloured circle (ETH `#2B3557`/`#AFC0FF`,
USDC `#1D3A63`/`#7DB6FF`, SOL `#35265A`/`#C7A8FF`, ARB `#1E3A4A`/`#8FD0F2`; any other ticker gets one colour pair of
the same family, always the same one).

## Rules of the screens

- No money action without the **"What changes in your balance"** review and the safety check beside it.
- The check card lists only what the wallet really ran: look-alike and contact check of the address, the
  arithmetic and warnings of the simulation, whether the send would leave without Tor. It is green when all pass and
  amber, with the reason, when one does not. A claim the wallet cannot verify (for example "genuine token of the
  issuer") is not shown.
- A warning says what happened, why it is a risk, and what to do.
- The safety tip on the home screen appears only while a protection is really off, and says how many.
- No neon gradients, 3D coins, emoji or "space" imagery. Glints and the card shine are off by default.
- All text is in simple words; addresses and contracts are shortened and grey, except where every character
  matters (the destination of a send is shown whole).
- Legal text is not written into the app: the menu items open the documents on Altumptic's own pages.

## Screens

Phone (390×844): Wallet · Collections · Swap · History · Market in the bottom bar; the home screen, send,
review, swap, market, asset page and settings. Desktop (1440×900): a 248 px menu, search, the 56 px balance with the
four actions, the tokens as cards, and a 360 px Market panel. Screenshots: `docs/assets/noro-*.png`, drawn
by the app: `NORO_SHOTS_DIR=docs/assets dotnet test desktop/tests/Umbrella.Wallet.UiTests --filter ScreenshotTool`.

## Not built yet

- **The browser extension (360×600)** is not part of this change. It is a separate platform (a WebExtension with its
  own code, keys and site provider) and is not safe to rush. The design above is meant to carry over to it.
- Some screens keep their earlier layout inside the new look and are reworked in later steps (see the roadmap).
