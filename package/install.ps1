# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Installs or updates NetTrain. Safe to run again: it replaces the old version and keeps your settings.
#   install.ps1              asks whether to start NetTrain when you sign in
#   install.ps1 -Startup     start with Windows, don't ask
#   install.ps1 -NoStartup   don't start with Windows, don't ask
param([switch]$Startup, [switch]$NoStartup)

$ErrorActionPreference = 'Stop'

# Relaunch elevated if needed.
$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($Startup) { $argList += '-Startup' }
    if ($NoStartup) { $argList += '-NoStartup' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

$source = Join-Path $PSScriptRoot 'NetTrain.exe'
if (-not (Test-Path $source)) {
    $built = Join-Path (Split-Path $PSScriptRoot -Parent) 'NetTrain.exe'
    if (Test-Path $built) { $source = $built }
    else { throw "NetTrain.exe not found. Run build.cmd first, or use a release zip." }
}

# .NET Framework 4.7.2+ is built into Windows 10 (1803+) and 11. Check anyway.
$release = (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full' -ErrorAction SilentlyContinue).Release
if (-not $release -or $release -lt 461808) {
    Write-Warning "NetTrain needs .NET Framework 4.7.2 or newer. Install it from https://dotnet.microsoft.com/download/dotnet-framework and run this again."
    Read-Host 'Press Enter to close'
    exit 1
}

# This app used to be called NetSwitch. Remove an old NetSwitch install and bring its settings along.
$oldName = 'NetSwitch'
$oldDir = Join-Path $env:ProgramFiles $oldName
$oldExe = Join-Path $oldDir "$oldName.exe"
$oldData = Join-Path $env:ProgramData $oldName
$oldRules = Get-NetFirewallRule -Group $oldName -ErrorAction SilentlyContinue
if ((Test-Path $oldExe) -or $oldRules -or (Get-ScheduledTask -TaskName $oldName -ErrorAction SilentlyContinue)) {
    Write-Host "Removing the old $oldName version..."
    Get-Process $oldName -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
    if (Test-Path $oldExe) { Start-Process $oldExe -ArgumentList '--reset', '--quiet' -Wait } # restores firewall defaults
    Get-NetFirewallRule -Group $oldName -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue
    logman stop "$oldName-Traffic" -ets 2>$null | Out-Null
    Unregister-ScheduledTask -TaskName $oldName -Confirm:$false -ErrorAction SilentlyContinue
    Remove-Item (Join-Path $env:ProgramData "Microsoft\Windows\Start Menu\Programs\$oldName.lnk") -Force -ErrorAction SilentlyContinue
    Remove-Item $oldDir -Recurse -Force -ErrorAction SilentlyContinue
}
$newData = Join-Path $env:ProgramData 'NetTrain'
if ((Test-Path $oldData) -and -not (Test-Path $newData)) {
    Copy-Item $oldData $newData -Recurse   # checked apps, usage history
    Remove-Item $oldData -Recurse -Force -ErrorAction SilentlyContinue
}

$dir = Join-Path $env:ProgramFiles 'NetTrain'
$exe = Join-Path $dir 'NetTrain.exe'
$updating = Test-Path $exe
$taskExists = $null -ne (Get-ScheduledTask -TaskName 'NetTrain' -ErrorAction SilentlyContinue)

# Start with Windows? Default: yes on a fresh install, keep the current choice when updating.
if ($Startup) { $wantStartup = $true }
elseif ($NoStartup) { $wantStartup = $false }
else {
    $default = if ($updating) { $taskExists } else { $true }
    $hint = if ($default) { '[Y/n]' } else { '[y/N]' }
    $answer = Read-Host "Start NetTrain automatically when you sign in? $hint"
    if ([string]::IsNullOrWhiteSpace($answer)) { $wantStartup = $default }
    else { $wantStartup = $answer.Trim().ToLower().StartsWith('y') }
}

# Close a running copy gracefully (it saves usage and stops tracing), then make sure it's gone.
$running = Get-Process NetTrain -ErrorAction SilentlyContinue
if ($running) {
    Write-Host 'Closing the running NetTrain...'
    Start-Process $source -ArgumentList '--quit' -Wait
    $running | Wait-Process -Timeout 8 -ErrorAction SilentlyContinue
    Get-Process NetTrain -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

New-Item -ItemType Directory -Force -Path $dir | Out-Null
Copy-Item $source $exe -Force
Unblock-File $exe   # remove the "downloaded from the internet" mark

# Start menu shortcut (all users)
$lnk = Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\NetTrain.lnk'
$shell = New-Object -ComObject WScript.Shell
$sc = $shell.CreateShortcut($lnk)
$sc.TargetPath = $exe
$sc.WorkingDirectory = $dir
$sc.Description = 'Choose which apps can use the internet'
$sc.Save()

# Start with Windows: a sign-in task with highest privileges, so there's no UAC prompt at every sign-in.
$mode = if ($wantStartup) { 'on' } else { 'off' }
Start-Process $exe -ArgumentList '--startup', $mode, '--quiet' -Wait

Start-Process $exe
Write-Host ''
if ($updating) { Write-Host "NetTrain was updated in $dir. Your settings and usage history were kept." }
else { Write-Host "NetTrain is installed in $dir" }
if ($wantStartup) { Write-Host 'It will start in the tray when you sign in. (Change this any time in its ... menu.)' }
else { Write-Host 'It will not start with Windows. (Turn that on any time in its ... menu.)' }
Write-Host 'Click the switch icon on the taskbar, or press Ctrl+Alt+N, to open it.'
Start-Sleep -Seconds 4
