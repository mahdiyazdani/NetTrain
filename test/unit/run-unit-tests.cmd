@echo off
rem SPDX-License-Identifier: GPL-3.0-or-later
rem Copyright (C) 2026 Mahdi Yazdani
rem Builds and runs the unit tests with the C# compiler that ships with Windows.
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0..\.."
"%CSC%" /nologo /target:exe /main:UT /out:"%TEMP%\NetTrain-unit.exe" ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll ^
  src\*.cs test\unit\UnitTests.cs
if errorlevel 1 (echo Unit test build failed. & exit /b 1)
"%TEMP%\NetTrain-unit.exe"
