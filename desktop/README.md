# Noro — source of the app

.NET 8 and Avalonia. One code base builds the Windows installer, the Linux package and the Android APK. There is no
server and no web app. What the wallet does is in [docs/FEATURES.md](../docs/FEATURES.md); what comes next is in
[docs/ROADMAP.md](../docs/ROADMAP.md); each release is in [CHANGELOG.md](../CHANGELOG.md).

| Project | What it holds |
|---|---|
| `src/Umbrella.Wallet.Core` | Keys, addresses, amounts, transaction building and signing. Never touches the network |
| `src/Umbrella.Wallet.Infrastructure` | The vault, files on disk, Tor, Monero's service, explorers and swap routes |
| `src/Umbrella.Wallet.App` | The screens, for desktop and phone |
| `src/Umbrella.Wallet.Android` | The Android shell |
| `tests/Umbrella.Wallet.Core.Tests` | Unit and scenario tests; the ones marked `Category=Live` ask real servers |
| `tests/Umbrella.Wallet.UiTests` | The real windows, drawn headless; also draws the screenshots in the docs |

`Umbrella` is the wallet's first name. It stays in the project names and the data folder so that installed copies keep
their wallets and settings.

## Build and run

The .NET 8 SDK ([global.json](../global.json) names the version). Tor and Monero are fetched once, pinned by hash
([THIRD_PARTY_NOTICES.md](../THIRD_PARTY_NOTICES.md)):

```powershell
pwsh desktop/scripts/fetch-tor.ps1
pwsh desktop/scripts/fetch-monero.ps1
dotnet run --project desktop/src/Umbrella.Wallet.App
```

```bash
dotnet test desktop/Umbrella.Wallet.sln --filter "Category!=Live"
```

Installers, the APK and other systems: [docs/building.md](../docs/building.md).

## Limits

No independent audit yet ([AUDIT_STATUS.md](../AUDIT_STATUS.md)) and no hardware-wallet signing yet (roadmap P2.1). What
is defended and where the defence ends: [THREAT_MODEL.md](../THREAT_MODEL.md).
