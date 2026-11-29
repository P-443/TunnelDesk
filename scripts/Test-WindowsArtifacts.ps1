[CmdletBinding()]
param([string]$PortableExe = (Resolve-Path "$PSScriptRoot/../artifacts/portable/TunnelDesk.exe").Path, [string]$Installer = (Resolve-Path "$PSScriptRoot/../artifacts/installer/TunnelDesk-Setup-x64.exe").Path)
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'Windows artifact smoke test must run on Windows.' }
function Assert-Window([string]$Exe) {
  $p = Start-Process -FilePath $Exe -PassThru
  try {
    $deadline = (Get-Date).AddSeconds(30)
    do { Start-Sleep -Milliseconds 500; $p.Refresh() } while ($p.MainWindowHandle -eq 0 -and (Get-Date) -lt $deadline)
    if ($p.MainWindowHandle -eq 0) { throw "No visible MainWindowHandle for $Exe" }
    if ($p.MainWindowTitle -notmatch 'TunnelDesk') { throw "Unexpected window title: $($p.MainWindowTitle)" }
  } finally { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}
Assert-Window $PortableExe
$Target = Join-Path $env:TEMP ('TunnelDeskSmoke-' + [guid]::NewGuid().ToString('N'))
& $Installer /VERYSILENT /SUPPRESSMSGBOXES /DIR=$Target /TASKS=desktopicon
$Installed = Join-Path $Target 'TunnelDesk.exe'
if (-not (Test-Path $Installed)) { throw 'Installed executable missing.' }
Assert-Window $Installed
$Uninstall = Get-ChildItem $Target -Filter 'unins*.exe' | Select-Object -First 1
if (-not $Uninstall) { throw 'Uninstaller missing.' }
& $Uninstall.FullName /VERYSILENT /SUPPRESSMSGBOXES
Start-Sleep -Seconds 2
if (Test-Path $Installed) { throw 'Uninstall cleanup failed.' }
