# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Runs inside Windows Sandbox (started by Start-Sandbox.ps1). Builds from source, runs every test
# including Trip Mode, then installs NetTrain so you can try the tray flyout by hand.
param([switch]$Inner)

if (-not $Inner) {
    # The logon command runs without a visible window; reopen in one you can watch.
    Start-Process powershell.exe -ArgumentList '-NoExit', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', $PSCommandPath, '-Inner'
    exit
}

$ErrorActionPreference = 'Continue'
$Host.UI.RawUI.WindowTitle = 'NetTrain test sandbox'
$work = 'C:\NetTrain-test'
Remove-Item $work -Recurse -Force -ErrorAction SilentlyContinue
Copy-Item 'C:\NetTrain-src' $work -Recurse -Force
Set-Location $work

Write-Host '== Building from source with the C# compiler that ships with Windows'
cmd /c build.cmd
if (Test-Path "$work\NetTrain.exe") {
    Copy-Item "$work\NetTrain.exe" "$work\package\NetTrain.exe" -Force
} else {
    Write-Warning 'Build failed; testing the prebuilt package\NetTrain.exe instead.'
}

Write-Host ''
Write-Host '== Making sure Windows Firewall is on'
Set-NetFirewallProfile -All -Enabled True

Write-Host ''
Write-Host '== Self-test (includes Trip Mode)'
& "$work\test\run-tests.ps1" -Exe "$work\package\NetTrain.exe" -IncludeTripMode
$testResult = $LASTEXITCODE

Write-Host ''
Write-Host '== Installing and launching NetTrain'
& "$work\package\install.ps1" -NoStartup

Write-Host ''
if ($testResult -eq 0) { Write-Host 'Tests passed.' -ForegroundColor Green } else { Write-Host 'Some tests failed, see above.' -ForegroundColor Red }
Write-Host 'NetTrain is running in the tray (bottom-right). Things to try:'
Write-Host '  - Open Edge, browse a bit, and watch it appear in the list with a usage bar'
Write-Host '  - Check Edge, flip the switch on, and confirm pages still load'
Write-Host '  - Uncheck Edge and confirm pages stop loading'
Write-Host '  - Right-click a row > Always block, with the switch off'
Write-Host '  - In this window: curl.exe -I https://www.microsoft.com  (blocked while the switch is on unless curl is checked)'
