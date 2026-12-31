# DeepSeek Peak Warner

DeepSeek Peak Warner is a Windows tray utility that warns when VS Code is open during DeepSeek peak
pricing, shows your balance, spending and model usage, and explains cheap vs expensive times in plain
English.

## What It Does

- Warns when the watched app (default `Code` / VS Code) is open during expensive pricing.
- Shows current cheap vs expensive pricing, balance, spend today, money-left estimate, and a today
  timeline.
- Shows today's spending split into expensive (peak) and cheap (off-peak) halves with per-model
  tokens, requests, cost, and share of today's spend.
- Shows balance, a spending chart, recent balance changes, and a models-you-used table on the
  Balance page.
- Lets you edit expensive pricing windows in UTC, with defaults 01:00–04:00 and 06:00–10:00 UTC,
  Monday–Friday.
- Lets you pick the watched app with **Browse…** (an `.exe` path is reverse-truncated in the field
  with the full path in the tooltip), or type a plain process name such as `Code`.
- Remembers an auto-select top-up amount ($2–$500, default $20) for the Add money button. The
  DeepSeek top-up page has no documented preselect parameter, so the amount is sent as an
  `?amount=` hint and also copied to the clipboard for quick entry.
- Shows shimmer placeholders from DevWinUI while balance and usage data are loading.
- Keeps per-user settings in `%LOCALAPPDATA%\DeepSeekPeakWarner\settings.json`.

## Data Sources and Privacy

- Balance uses the official endpoint `GET https://api.deepseek.com/user/balance` with your API key.
- Model usage and daily spending use the DeepSeek platform web-session token and undocumented
  `/api/v0/usage/by_api_key/amount` and `/api/v0/usage/by_api_key/cost` endpoints; the token may
  expire and can be replaced in Settings. When platform daily costs are available they are
  authoritative for the selected range; local balance samples are the fallback.
- The platform accepts at most 31 days per usage request, so longer ranges (Past 3 months, custom)
  are fetched in sequential chunks and aggregated. Balance's Spending chart, Models card, and
  day-grouped Recent changes all use that same platform data; ranges over 31 days chart weekly.
- Dashboard spend today, this week, and money-left estimate use the same merged spending data. The
  peak vs off-peak spending card uses today's hourly platform buckets classified by the app's
  configured peak windows.
- The API key and session token are encrypted per Windows user with DPAPI and sent only to DeepSeek.
- Useful links: `https://platform.deepseek.com/top_up`, `https://platform.deepseek.com/usage`, and
  `https://platform.deepseek.com/api_keys`.

## Versioning

The single source of truth for the version is `DeepSeekPeakWarner.csproj`:

- `Version`
- `AssemblyVersion`
- `FileVersion`
- `InformationalVersion`

The About dialog reads the version from assembly metadata, and `installer/Build-Installer.ps1` reads
the version from the csproj for the installer filename and installer metadata. Do not duplicate the
version elsewhere.

Bump rule (semantic versioning):

- **Patch** (`1.1.0` → `1.1.1`): bug fixes and small corrections.
- **Minor** (`1.1.0` → `1.2.0`): new features or user-visible additions that remain compatible.
- **Major** (`1.1.0` → `2.0.0`): breaking changes, such as incompatible settings or data changes.

When bumping, update all four version properties in the csproj together.

## Build and Installer

```powershell
dotnet build -p:Platform=x64
pwsh -File installer\Build-Installer.ps1
```

The installer script publishes a self-contained x64 app, builds the per-user installer, and copies
`DeepSeekPeakWarner-Setup-<version>-x64.exe` to the current user's Desktop. See
[installer/README.md](installer/README.md) for install, silent switches, and uninstall behavior.

## Repository

- Source: <https://github.com/JDKoll1982/MTM_DeepSeekPeakWarner>
- Built with WinUI 3 and .NET 10 for Windows x64.
