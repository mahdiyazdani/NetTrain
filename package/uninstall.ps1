# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Removes NetTrain, its firewall rules and its sign-in task.
#   uninstall.ps1                remove everything, including settings and usage history
#   uninstall.ps1 -KeepSettings  keep C:\ProgramData\NetTrain (checked apps, usage history)
param([switch]$KeepSettings)

$ErrorActionPreference = 'Continue'

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = @('-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($KeepSettings) { $argList += '-KeepSettings' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

$dir = Join-Path $env:ProgramFiles 'NetTrain'
$exe = Join-Path $dir 'NetTrain.exe'

$running = Get-Process NetTrain -ErrorAction SilentlyContinue
if ($running) {
    if (Test-Path $exe) { Start-Process $exe -ArgumentList '--quit' -Wait }
    $running | Wait-Process -Timeout 8 -ErrorAction SilentlyContinue
    Get-Process NetTrain -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep -Milliseconds 500
}

# Restore normal internet access and delete NetTrain's firewall rules.
if (Test-Path $exe) {
    Start-Process $exe -ArgumentList '--reset', '--quiet' -Wait
} else {
    # Without the exe we can't read the saved defaults, so fall back to Windows' normal setting.
    Set-NetFirewallProfile -All -DefaultOutboundAction Allow -ErrorAction SilentlyContinue
}
# Fallback in case the exe is already gone: delete any rules in the NetTrain group.
Get-NetFirewallRule -Group 'NetTrain' -ErrorAction SilentlyContinue | Remove-NetFirewallRule -ErrorAction SilentlyContinue

# Stop the network usage trace session if it was left running.
logman stop NetTrain-Traffic -ets 2>$null | Out-Null

Unregister-ScheduledTask -TaskName 'NetTrain' -Confirm:$false -ErrorAction SilentlyContinue
Remove-Item (Join-Path $env:ProgramData 'Microsoft\Windows\Start Menu\Programs\NetTrain.lnk') -Force -ErrorAction SilentlyContinue
Remove-Item $dir -Recurse -Force -ErrorAction SilentlyContinue
if (-not $KeepSettings) {
    Remove-Item (Join-Path $env:ProgramData 'NetTrain') -Recurse -Force -ErrorAction SilentlyContinue
}

Write-Host 'NetTrain has been removed.'
Start-Sleep -Seconds 3
