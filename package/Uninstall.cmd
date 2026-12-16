@echo off
rem SPDX-License-Identifier: GPL-3.0-or-later
rem Copyright (C) 2026 Mahdi Yazdani
powershell -NoProfile -ExecutionPolicy Bypass -File "%~dp0uninstall.ps1" %*
