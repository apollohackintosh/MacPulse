# Builds dist/WinPulse.msi: a self-contained WinPulse (the .NET runtime is inside the exe) in a per-user MSI.
# Usage: pwsh packaging/windows/build-msi.ps1 [-Version 1.0.0]
# Needs the .NET 8 SDK. Installs the WiX v5 tool and its Util extension on first run.
param([string]$Version = "1.0.0")
$ErrorActionPreference = 'Stop'
$root = Resolve-Path "$PSScriptRoot\..\.."
$pub = Join-Path $root "build\winpulse-publish"
$dist = Join-Path $root "dist"
New-Item -ItemType Directory -Force $dist | Out-Null
Remove-Item -Recurse -Force $pub -ErrorAction SilentlyContinue

Write-Host "==> Publishing WinPulse $Version (self-contained, win-x64)"
dotnet publish "$root\windows\WinPulse\WinPulse.csproj" -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -p:EnableCompressionInSingleFile=true `
  -p:PublishReadyToRun=true -p:Version=$Version -o $pub
if ($LASTEXITCODE) { throw "publish failed" }

Write-Host "==> WiX"
if (-not (Get-Command wix -ErrorAction SilentlyContinue)) {
  dotnet tool install --global wix --version 5.0.2
  $env:PATH += ";$env:USERPROFILE\.dotnet\tools"
}
wix extension add -g WixToolset.Util.wixext/5.0.2 | Out-Null

$msi = Join-Path $dist "WinPulse.msi"
wix build "$PSScriptRoot\WinPulse.wxs" -arch x64 -ext WixToolset.Util.wixext `
  -d Version=$Version -d PublishDir=$pub -d IconFile="$root\packaging\icons\pulse.ico" -o $msi
if ($LASTEXITCODE) { throw "wix build failed" }
Remove-Item (Join-Path $dist "WinPulse.wixpdb") -ErrorAction SilentlyContinue
Get-Item $msi | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}}
