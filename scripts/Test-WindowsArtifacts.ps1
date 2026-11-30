[CmdletBinding()]
param([string]$PortableExe, [string]$Installer)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $PortableExe) { $PortableExe = Join-Path $root 'artifacts/portable/TunnelDesk.exe' }
if (-not $Installer) { $Installer = Join-Path $root 'artifacts/installer/TunnelDesk-Setup-x64.exe' }

$isWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or [Environment]::OSVersion.Platform -in @('Win32NT','Win32Windows')
if (-not $isWindows) { throw 'Windows artifact smoke test must run on Windows.' }

$logPath = Join-Path $env:LOCALAPPDATA 'TunnelDesk/Logs/runtime.log'

function Assert-Started([string]$Exe) {
  $baseline = if (Test-Path $logPath) { (Get-Item $logPath).LastWriteTimeUtc } else { [DateTime]::MinValue }
  $p = Start-Process -FilePath $Exe -PassThru
  try {
    $deadline = (Get-Date).AddSeconds(30)
    do {
      Start-Sleep -Milliseconds 500
      $p.Refresh()
      $visible = $p.MainWindowHandle -ne 0 -and $p.MainWindowTitle -match 'TunnelDesk'
      $logged = (Test-Path $logPath) -and
        (Get-Item $logPath).LastWriteTimeUtc -ge $baseline -and
        ((Get-Content $logPath -Raw) -match 'Main window shown')
    } while (-not $visible -and -not $logged -and (Get-Date) -lt $deadline)

    if (-not $visible -and -not $logged) { throw "TunnelDesk did not start: $Exe" }
  } finally { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
}

Assert-Started $PortableExe
$Target = Join-Path $env:TEMP ('TunnelDeskSmoke-' + [guid]::NewGuid().ToString('N'))
$installerProcess = Start-Process -FilePath $Installer -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES',"/DIR=$Target",'/TASKS=desktopicon') -Wait -PassThru
if ($installerProcess.ExitCode -ne 0) { throw "Installer failed with exit code $($installerProcess.ExitCode)." }
$Installed = Join-Path $Target 'TunnelDesk.exe'
if (-not (Test-Path $Installed)) { throw 'Installed executable missing.' }
Assert-Started $Installed
$Uninstall = Get-ChildItem $Target -Filter 'unins*.exe' | Select-Object -First 1
if (-not $Uninstall) { throw 'Uninstaller missing.' }
$uninstallProcess = Start-Process -FilePath $Uninstall.FullName -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES') -Wait -PassThru
if ($uninstallProcess.ExitCode -ne 0) { throw "Uninstaller failed with exit code $($uninstallProcess.ExitCode)." }
Start-Sleep -Seconds 2
if (Test-Path $Installed) { throw 'Uninstall cleanup failed.' }
Write-Host 'Windows artifact smoke test passed.'
