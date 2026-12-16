# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Runs NetTrain's self-test on this PC and prints the report.
#   test\run-tests.ps1                  safe checks + a per-app block test on curl.exe
#   test\run-tests.ps1 -IncludeTripMode also test Trip Mode (all running apps stay allowed; only curl.exe is blocked for a few seconds)
#   test\run-tests.ps1 -Exe <path>      test a specific NetTrain.exe (default: package\NetTrain.exe, then the installed copy)
param([string]$Exe, [switch]$IncludeTripMode)

$principal = New-Object Security.Principal.WindowsPrincipal([Security.Principal.WindowsIdentity]::GetCurrent())
if (-not $principal.IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)) {
    $argList = @('-NoExit', '-NoProfile', '-ExecutionPolicy', 'Bypass', '-File', "`"$PSCommandPath`"")
    if ($Exe) { $argList += @('-Exe', "`"$Exe`"") }
    if ($IncludeTripMode) { $argList += '-IncludeTripMode' }
    Start-Process powershell.exe -Verb RunAs -ArgumentList $argList
    exit
}

$root = Split-Path $PSScriptRoot -Parent
if (-not $Exe) {
    foreach ($c in @((Join-Path $root 'NetTrain.exe'), (Join-Path $root 'package\NetTrain.exe'), (Join-Path $env:ProgramFiles 'NetTrain\NetTrain.exe'))) {
        if (Test-Path $c) { $Exe = $c; break }
    }
}
if (-not $Exe -or -not (Test-Path $Exe)) { Write-Error 'NetTrain.exe not found. Run build.cmd or pass -Exe.'; exit 2 }

$report = Join-Path $env:TEMP 'NetTrain-selftest.txt'
Remove-Item $report -ErrorAction SilentlyContinue
$a = @('--selftest', '--report', "`"$report`"")
if ($IncludeTripMode) { $a += '--trip' }

Write-Host "Testing $Exe ..."
$p = Start-Process $Exe -ArgumentList $a -Wait -PassThru
Write-Host ''
if (Test-Path $report) { Get-Content $report } else { Write-Warning 'No report was written.' }
exit $p.ExitCode
