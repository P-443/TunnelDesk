[CmdletBinding()]
param([Parameter(Mandatory)][string]$Version, [string]$Configuration = 'Release')
$ErrorActionPreference = 'Stop'
$Root = (Resolve-Path "$PSScriptRoot/..").Path
$Portable = Join-Path $Root 'artifacts/portable'
$Package = Join-Path $Root 'artifacts/package'
$Installer = Join-Path $Root 'artifacts/installer'
New-Item -ItemType Directory -Force -Path $Portable,$Package,$Installer | Out-Null
dotnet publish "$Root/src/TunnelDesk.App/TunnelDesk.App.csproj" -c $Configuration -r win-x64 --self-contained true -p:PublishSingleFile=true -p:EnableWindowsTargeting=true --no-restore -o $Portable
Compress-Archive -Force -Path (Join-Path $Portable 'TunnelDesk.exe') -DestinationPath (Join-Path $Package 'TunnelDesk-portable-win-x64.zip')
$env:TUNNELDESK_VERSION = $Version
$env:TUNNELDESK_PUBLISH_DIR = $Portable
$env:TUNNELDESK_INSTALLER_DIR = $Installer
$iscc = (Get-Command iscc.exe -ErrorAction SilentlyContinue) ?? (Get-Command iscc -ErrorAction SilentlyContinue)
if (-not $iscc) { throw 'Inno Setup compiler is required (pinned by CI) but was not found on PATH.' }
& $iscc.Source (Join-Path $Root 'installer/TunnelDesk.iss')
Get-ChildItem $Portable,$Package,$Installer -File | Get-FileHash -Algorithm SHA256 | ForEach-Object { "$($_.Hash.ToLowerInvariant())  $($_.Path | Split-Path -Leaf)" } | Set-Content (Join-Path $Package 'SHA256SUMS.txt')
