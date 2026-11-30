[CmdletBinding()]
param([string]$PortableExe, [string]$Installer)
$ErrorActionPreference = 'Stop'

$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if (-not $PortableExe) { $PortableExe = Join-Path $root 'artifacts/portable/TunnelDesk.exe' }
if (-not $Installer) { $Installer = Join-Path $root 'artifacts/installer/TunnelDesk-Setup-x64.exe' }

$isWindows = $PSVersionTable.PSEdition -eq 'Desktop' -or [Environment]::OSVersion.Platform -in @('Win32NT','Win32Windows')
if (-not $isWindows) { throw 'Windows artifact smoke test must run on Windows.' }

$logPath = Join-Path $env:LOCALAPPDATA 'TunnelDesk/Logs/runtime.log'
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes

function Assert-Ui([System.Diagnostics.Process]$Process) {
  $automationRoot = $null
  for ($attempt = 0; $attempt -lt 20 -and -not $automationRoot; $attempt++) {
    try { $automationRoot = [System.Windows.Automation.AutomationElement]::FromHandle($Process.MainWindowHandle) }
    catch { }
    if (-not $automationRoot) { Start-Sleep -Milliseconds 250 }
  }
  if (-not $automationRoot) { throw 'Could not read the TunnelDesk UI tree.' }

  $all = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition)
  $names = @()
  foreach ($element in $all) { $names += $element.Current.Name }
  if ($names -notcontains '0.0.0.0:443') { throw 'Profile view does not show the fixed 0.0.0.0:443 endpoint.' }
  foreach ($nav in @('SSH Profile', 'Account', 'Logs')) {
    if ($names -notcontains $nav) { throw "Navigation item '$nav' is missing." }
  }
  foreach ($required in @('Local-SSH', 'Start SSH', 'Copy profile URI', 'Reset profile host')) {
    if ($names -notcontains $required) { throw "Profile control '$required' is missing." }
  }

  $accountCondition = New-Object System.Windows.Automation.PropertyCondition(
    [System.Windows.Automation.AutomationElement]::NameProperty, 'Account')
  $accountSelected = $false
  foreach ($candidate in $automationRoot.FindAll(
    [System.Windows.Automation.TreeScope]::Descendants, $accountCondition)) {
    try {
      $candidate.GetCurrentPattern(
        [System.Windows.Automation.SelectionItemPattern]::Pattern).Select() | Out-Null
      $accountSelected = $true
      break
    } catch { }
  }
  if (-not $accountSelected) { throw "Account tab cannot be selected." }
  Start-Sleep -Milliseconds 300

  $all = $automationRoot.FindAll([System.Windows.Automation.TreeScope]::Descendants,
    [System.Windows.Automation.Condition]::TrueCondition)
  $names = @()
  foreach ($element in $all) { $names += $element.Current.Name }
  foreach ($required in @('Account URL', 'TLS SNI profile', 'Copy TLS SNI profile', 'Copy UDP details')) {
    if ($names -notcontains $required) { throw "Account control '$required' is missing." }
  }

}

function Assert-Started([string]$Exe) {
  $baselineLength = if (Test-Path $logPath) { (Get-Item $logPath).Length } else { 0 }
  $p = Start-Process -FilePath $Exe -PassThru
  try {
    $deadline = (Get-Date).AddSeconds(30)
    do {
      Start-Sleep -Milliseconds 500
      $p.Refresh()
      $visible = -not $p.HasExited -and $p.MainWindowHandle -ne 0 -and $p.MainWindowTitle -match 'TunnelDesk'

      $logged = $false
      if ((Test-Path $logPath) -and (Get-Item $logPath).Length -gt $baselineLength) {
        $stream = [System.IO.File]::Open($logPath, 'Open', 'Read', 'ReadWrite')
        try {
          $stream.Seek($baselineLength, 'Begin') | Out-Null
          $reader = New-Object System.IO.StreamReader($stream)
          try { $logged = $reader.ReadToEnd() -match 'Main window shown' }
          finally { $reader.Dispose() }
        } finally { $stream.Dispose() }
      }
    } while (-not $visible -and -not $logged -and -not $p.HasExited -and (Get-Date) -lt $deadline)

    if ($p.HasExited -and -not $visible -and -not $logged) {
      throw "TunnelDesk exited with code $($p.ExitCode): $Exe"
    }
    if (-not $visible -and -not $logged) { throw "TunnelDesk did not start: $Exe" }
    if (-not $p.HasExited) { Assert-Ui $p }
  } finally {
    if (-not $p.HasExited) { Stop-Process -Id $p.Id -Force -ErrorAction SilentlyContinue }
  }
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
