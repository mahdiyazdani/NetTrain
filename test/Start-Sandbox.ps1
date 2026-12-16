# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Opens a throwaway Windows Sandbox with NetTrain built, tested and running inside it.
# Nothing you do in there (firewall rules, Trip Mode) affects your real PC, and it's all gone when you close it.
#
# Needs Windows 10/11 Pro, Enterprise or Education with Windows Sandbox turned on. To turn it on (admin PowerShell, then restart):
#   Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All

$sandbox = Join-Path $env:windir 'System32\WindowsSandbox.exe'
if (-not (Test-Path $sandbox)) {
    Write-Host 'Windows Sandbox is not turned on.'
    Write-Host 'Run this in an admin PowerShell, restart, then try again:'
    Write-Host '  Enable-WindowsOptionalFeature -Online -FeatureName Containers-DisposableClientVM -All'
    Write-Host '(Windows Home editions do not include Sandbox. Use the GitHub Actions workflow or a VM instead.)'
    exit 1
}

$root = [Security.SecurityElement]::Escape((Split-Path $PSScriptRoot -Parent))
$wsb = Join-Path $env:TEMP 'NetTrain-test.wsb'
@"
<Configuration>
  <Networking>Enable</Networking>
  <MappedFolders>
    <MappedFolder>
      <HostFolder>$root</HostFolder>
      <SandboxFolder>C:\NetTrain-src</SandboxFolder>
      <ReadOnly>true</ReadOnly>
    </MappedFolder>
  </MappedFolders>
  <LogonCommand>
    <Command>powershell.exe -NoProfile -ExecutionPolicy Bypass -File C:\NetTrain-src\test\sandbox-setup.ps1</Command>
  </LogonCommand>
</Configuration>
"@ | Set-Content -Path $wsb -Encoding UTF8

Start-Process $wsb
Write-Host 'Windows Sandbox is starting. A PowerShell window inside it will build NetTrain, run the tests, then launch the app.'
