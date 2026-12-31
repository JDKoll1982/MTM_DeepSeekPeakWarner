# DeepSeek Peak Warner Installer

Builds a self-contained, per-user Windows installer for DeepSeek Peak Warner and places the versioned setup executable on the current user's Desktop.

## Prerequisites

- .NET 10 SDK
- Windows x64

## Build

Run from the repository root:

```powershell
pwsh -File installer\Build-Installer.ps1
```

The script:

- reads `Version` from `DeepSeekPeakWarner.csproj` (the single source of truth)
- publishes `DeepSeekPeakWarner.csproj` with `-c Release -r win-x64 --self-contained true -p:Platform=x64`
- zips the published folder into `artifacts/installer/payload.zip`
- builds the self-contained single-file WinForms installer with the payload and uninstaller embedded, passing the csproj version as installer metadata
- copies the result to `%USERPROFILE%\Desktop\DeepSeekPeakWarner-Setup-<version>-x64.exe`

Optional parameters: `-Configuration`, `-OutputDirectory`.

## Install behavior

- Per-user installation to `%LOCALAPPDATA%\Programs\DeepSeekPeakWarner`; administrator rights are not required.
- Creates a Start Menu shortcut named `DeepSeek Peak Warner`.
- Offers an optional desktop shortcut in the interactive installer UI.
- Registers an uninstaller under `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeepSeekPeakWarner`, visible in Settings > Apps.
- Upgrade and uninstall remove only program files and shortcuts; `%LOCALAPPDATA%\DeepSeekPeakWarner\settings.json` is preserved.

## Silent install

```powershell
& "$env:USERPROFILE\Desktop\DeepSeekPeakWarner-Setup-1.2.0-x64.exe" /silent
& "$env:USERPROFILE\Desktop\DeepSeekPeakWarner-Setup-1.2.0-x64.exe" /silent /desktop
```

Optional switches: `/desktop` creates the desktop shortcut, `/launch` starts the installed app after installation.

## Packaging notes

- The app is published as a folder rather than single-file because WinUI 3 + `H.NotifyIcon` single-file publishing relies on the legacy `IncludeAllContentForSelfExtract` mode and emits `NETSDK1244`.
- An MSIX package was tested with the NuGet SDK `makeappx`/`signtool` tools, but per-user installation requires a trusted signing root; self-signed MSIX activation failed with `0x800B0109` (root certificate not trusted) and importing the root certificate into `CurrentUser\Root` requires interactive consent. The self-extracting WinForms setup avoids that requirement.
- Publish, payload, and installer build outputs live under `artifacts/`, which is already ignored along with `bin/` and `obj/`. Binary outputs and the installer are not committed.
