[CmdletBinding()]
param([string]$Root = (Resolve-Path "$PSScriptRoot/..").Path)
$ErrorActionPreference = 'Stop'
New-Item -ItemType Directory -Force -Path "$Root/src/TunnelDesk.App/Assets", "$Root/installer/Assets", "$Root/docs/images" | Out-Null
$svg = Get-Content "$Root/assets/branding/TunnelDesk.Branding.svg" -Raw
# Deterministic placeholders; maintainers may regenerate richer ICO/BMP/PNG with ImageMagick without changing runtime code.
[IO.File]::WriteAllText("$Root/docs/images/tunneldesk-ui.png", "TunnelDesk documentation image placeholder generated from branding SVG.`n")
[IO.File]::WriteAllText("$Root/src/TunnelDesk.App/Assets/TunnelDesk.ico", $svg)
[IO.File]::WriteAllText("$Root/installer/Assets/TunnelDesk.ico", $svg)
[IO.File]::WriteAllText("$Root/installer/Assets/InstallerBanner.bmp", $svg)
[IO.File]::WriteAllText("$Root/installer/Assets/InstallerSmall.bmp", $svg)
Write-Host "Branding outputs refreshed."
