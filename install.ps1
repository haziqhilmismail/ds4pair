# Installs DS4Pair, or removes it with -Uninstall. Run it as your normal user: it asks for admin rights itself.
param([switch]$Uninstall, [string]$UserSid)
$ErrorActionPreference = 'Stop'
$dir = Join-Path ([Environment]::GetFolderPath('ProgramFiles')) 'DS4Pair'
$exe = "$dir\DS4Pair.exe"
$task = 'DS4Pair'
$me = [Security.Principal.WindowsIdentity]::GetCurrent()
$admin = ([Security.Principal.WindowsPrincipal]$me).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)

if (-not [Environment]::Is64BitProcess) { throw 'Run this from 64-bit PowerShell.' }

if (-not $UserSid) {
  if ($admin) { throw 'Run this from a normal PowerShell window, not as administrator. The tray icon must not have admin rights.' }

  $arguments = "-NoProfile -ExecutionPolicy Bypass -File `"$PSCommandPath`" -UserSid $($me.User.Value)"
  if ($Uninstall) { $arguments += ' -Uninstall' }
  $elevated = Start-Process "$env:windir\System32\WindowsPowerShell\v1.0\powershell.exe" -Verb RunAs -Wait -PassThru -ArgumentList $arguments
  if ($elevated.ExitCode -ne 0) { throw 'The admin part failed. Fix the error that it showed, then run this script again.' }

  $links = 'Startup', 'Programs' | ForEach-Object { Join-Path ([Environment]::GetFolderPath($_)) 'DS4Pair.lnk' }
  if ($Uninstall) {
    $links | Where-Object { Test-Path $_ } | Remove-Item
    'DS4Pair is removed.'
    return
  }
  $shell = New-Object -ComObject WScript.Shell
  foreach ($path in $links) {
    $link = $shell.CreateShortcut($path)
    $link.TargetPath = $exe
    $link.WorkingDirectory = $dir
    $link.Save()
  }
  Start-Process $exe -WorkingDirectory $dir
  'DS4Pair is installed and running. Look for the green icon near the clock.'
  return
}

# From here on: admin rights.
try {
  if (-not $admin) { throw 'No admin rights.' }
  $UserSid = ([Security.Principal.SecurityIdentifier]$UserSid).Value

  if (-not $Uninstall) {
    New-Item -ItemType Directory -Force $dir | Out-Null
    Copy-Item -LiteralPath "$PSScriptRoot\DS4Pair.cs" $dir -Force
    & "$env:windir\Microsoft.NET\Framework64\v4.0.30319\csc.exe" /nologo /target:winexe /out:"$dir\new.exe" "$dir\DS4Pair.cs"
    if ($LASTEXITCODE) { throw "The compiler failed with code $LASTEXITCODE." }
  }

  # Nothing that runs has changed up to here.
  if (Get-ScheduledTask $task -ErrorAction SilentlyContinue) { Stop-ScheduledTask $task }
  Get-Process DS4Pair -ErrorAction SilentlyContinue | Stop-Process -Force -PassThru | Wait-Process -Timeout 10

  if ($Uninstall) {
    if (Get-ScheduledTask $task -ErrorAction SilentlyContinue) { Unregister-ScheduledTask $task -Confirm:$false }
    if (Test-Path $dir) { Remove-Item $dir -Recurse -Force }
    exit 0
  }
  Move-Item "$dir\new.exe" $exe -Force

  # The task has no trigger. The tray icon starts it, and it can only run "DS4Pair.exe write".
  $settings = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit (New-TimeSpan -Minutes 1) -MultipleInstances Queue
  $action = New-ScheduledTaskAction -Execute "`"$exe`"" -Argument write
  $system = New-ScheduledTaskPrincipal -UserId 'S-1-5-18' -LogonType ServiceAccount -RunLevel Highest
  Register-ScheduledTask $task -Force -Principal $system -Settings $settings -Action $action -Description 'Writes the Bluetooth pairing back to a DualShock 4. Started by the DS4Pair tray icon.' | Out-Null

  # SYSTEM and administrators: full control. The user who installs: read and start, not change.
  $service = New-Object -ComObject Schedule.Service
  $service.Connect()
  $service.GetFolder('\').GetTask($task).SetSecurityDescriptor("O:BAD:(A;;FA;;;SY)(A;;FA;;;BA)(A;;GRGX;;;$UserSid)", 0)
} catch {
  Write-Host "FAILED: $_" -ForegroundColor Red
  Read-Host 'Press Enter to close'
  exit 1
}
