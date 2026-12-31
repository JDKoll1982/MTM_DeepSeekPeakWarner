param(
    [string]$Configuration = 'Release',
    [string]$OutputDirectory = (Join-Path $env:USERPROFILE 'Desktop')
)

$ErrorActionPreference = 'Stop'

$repoRoot = Split-Path -Parent $PSScriptRoot
$appProject = Join-Path $repoRoot 'DeepSeekPeakWarner.csproj'
$publishDir = Join-Path $repoRoot 'artifacts\publish\win-x64'
$installerStage = Join-Path $repoRoot 'artifacts\installer'
$payloadZip = Join-Path $installerStage 'payload.zip'
$installerProject = Join-Path $PSScriptRoot 'DeepSeekPeakWarner.Setup\DeepSeekPeakWarner.Setup.csproj'
$installerPublishDir = Join-Path $installerStage 'publish'

[xml]$projectXml = Get-Content -Raw $appProject
$Version = @($projectXml.Project.PropertyGroup.Version | Where-Object { -not [string]::IsNullOrWhiteSpace($_) }) | Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Could not read Version from $appProject."
}
$Version = $Version.Trim()
Write-Host "Version from csproj: $Version"

if (Test-Path $installerStage) {
    Remove-Item -Recurse -Force $installerStage
}

New-Item -ItemType Directory -Force -Path $installerStage | Out-Null

Write-Host 'Publishing application...'
dotnet publish $appProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:Platform=x64 `
    -o $publishDir
if ($LASTEXITCODE -ne 0) {
    throw 'Application publish failed.'
}

Write-Host 'Creating payload archive...'
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory(
    $publishDir,
    $payloadZip,
    [System.IO.Compression.CompressionLevel]::Optimal,
    $false)

Write-Host 'Building self-extracting installer...'
dotnet publish $installerProject `
    -c $Configuration `
    -r win-x64 `
    --self-contained true `
    -p:PublishSingleFile=true `
    -p:EnableCompressionInSingleFile=true `
    -p:PayloadZipPath=$payloadZip `
    -p:InstallerVersion=$Version `
    -o $installerPublishDir
if ($LASTEXITCODE -ne 0) {
    throw 'Installer publish failed.'
}

$installerExe = Join-Path $installerPublishDir 'DeepSeekPeakWarner-Setup.exe'
if (-not (Test-Path $installerExe)) {
    throw "Installer executable was not produced at $installerExe."
}

New-Item -ItemType Directory -Force -Path $OutputDirectory | Out-Null
$finalPath = Join-Path $OutputDirectory "DeepSeekPeakWarner-Setup-$Version-x64.exe"
Copy-Item -LiteralPath $installerExe -Destination $finalPath -Force

$size = (Get-Item $finalPath).Length
Write-Host "Installer created: $finalPath ($size bytes)"
