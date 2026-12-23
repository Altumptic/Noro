# Look and motion

How Noro looks, and the rules a change to the look has to keep. The code is `App/Theming.cs` (themes
and accents) and `App/App.axaml` (the styles that use them).

## Brand

Noro is made by Altumptic. The product keeps its own name and logo; Altumptic appears as the maker's
signature, drawn in ink, never in a colour of its own.

| Element | Rule |
|---|---|
| Headings and sums | Source Serif 4 |
| Text and controls | Inter |
| Accent | One at a time. Blue by default, the colour of the logo |
| Gain and loss | Green and red, used for figures only, never as an accent |
| Corners | One radius, 10 |
| Surfaces | Flat. No gradients or glow on controls |
| Coin icons | One flat circle in the coin's own colour with a white mark, built by `scripts/make-coin-icons.py` |

## Themes

Eight: **Noro** (default, dark), **Paper**, Snow, Sand, Sage, **Ink** (dark), Graphite, Midnight. A theme changes the
paper and the ink. It does not change the accent.

## Accents

The user picks one in Settings → Appearance: Noro blue, teal, violet, rose or graphite. Each accent has
two sets of colours, one for light themes and one for dark ones (`Theming.AccentColours`).

## Interface size

On a computer the whole interface can be drawn at 90, 100, 110 or 125 percent. On a phone the system's
own display size applies.

## Motion

Motion says that something changed. It never decorates, and nothing waits for it.

| Rule | Value |
|---|---|
| A page or a card appearing | 0.18 s, ease-out, moves 6 px at most |
| Another wallet opening | The page comes up over 0.26 s, so the change is seen |
| The intro window | Under half a second, then the wallet |
| Bounce, overshoot, looping effects on controls | Not used |
| Animations switched off in Settings | No intro window at all, and pages, cards and wallets change at once |

A style that animates a page or a card is written under `:is(Control).motion`, the class each shell carries
only while animations are on.

## What the tests require

`ThemingTests` and `ServerSetTests.Every_accent_reads_on_every_theme`:

- every theme has all 22 colours;
- body text reads at 4.5:1 or better (WCAG AA), muted text at 3:1;
- every accent reads at 4.5:1 on every theme, and so does the label on an accent button.

```powershell
dotnet test desktop/Umbrella.Wallet.sln -c Release --filter "FullyQualifiedName~Theming|FullyQualifiedName~Accent"
```

## Adding a theme or an accent

A theme is one entry in `Theming.Themes` and one palette of 22 colours in the order `Keys` declares, with
`.. AccentOnLight` or `.. AccentOnDark` in the accent places. An accent is one entry in `Theming.Accents`
(five colours for light, five for dark) and one name in each language (`accent.<id>`). Then run the tests.

## Never themed

**The QR plate in Receive stays white.** A QR code needs dark on light to scan.

---

📖 Back to [Documentation Index](INDEX.md)

## Noro (the default theme)

`noro` is the first theme and the default of a fresh install. Its tokens, type and rules are in
[NORO-DESIGN.md](NORO-DESIGN.md). It is a dark theme with one blue; the other themes stay available and share the
same layout. `Theming.cs` holds the palette, and `ThemingTests` checks that every text colour reads at 4.5:1.
