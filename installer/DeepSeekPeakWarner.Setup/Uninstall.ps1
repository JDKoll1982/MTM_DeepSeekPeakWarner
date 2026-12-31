param(
    [switch]$Quiet
)

$ErrorActionPreference = 'SilentlyContinue'

$installDir = Split-Path -Parent $MyInvocation.MyCommand.Path
$startMenuShortcut = Join-Path ([Environment]::GetFolderPath('Programs')) 'DeepSeek Peak Warner.lnk'
$desktopShortcut = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'DeepSeek Peak Warner.lnk'
$uninstallKey = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\DeepSeekPeakWarner'

Get-Process -Name 'DeepSeekPeakWarner' -ErrorAction SilentlyContinue |
    Where-Object { $_.Path -and $_.Path.StartsWith($installDir, [System.StringComparison]::OrdinalIgnoreCase) } |
    Stop-Process -Force -ErrorAction SilentlyContinue

Remove-Item -LiteralPath $startMenuShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $desktopShortcut -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $uninstallKey -Recurse -Force -ErrorAction SilentlyContinue

# Remove only the installed program files. %LOCALAPPDATA%\DeepSeekPeakWarner\settings.json is intentionally preserved.
Get-ChildItem -LiteralPath $installDir -Force -ErrorAction SilentlyContinue |
    Where-Object { $_.Name -ne 'Uninstall.ps1' } |
    Remove-Item -Recurse -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath (Join-Path $installDir 'Uninstall.ps1') -Force -ErrorAction SilentlyContinue
Remove-Item -LiteralPath $installDir -Force -ErrorAction SilentlyContinue

if (Test-Path -LiteralPath $installDir) {
    $cleanupCommand = "/c ping -n 3 127.0.0.1 >nul & rmdir /s /q `"$installDir`""
    Start-Process -FilePath "$env:WINDIR\System32\cmd.exe" -ArgumentList $cleanupCommand -WindowStyle Hidden
}

if (-not $Quiet) {
    Add-Type -AssemblyName System.Windows.Forms
    [System.Windows.Forms.MessageBox]::Show(
        'DeepSeek Peak Warner has been uninstalled. Your settings were preserved.',
        'DeepSeek Peak Warner',
        [System.Windows.Forms.MessageBoxButtons]::OK,
        [System.Windows.Forms.MessageBoxIcon]::Information) | Out-Null
}
