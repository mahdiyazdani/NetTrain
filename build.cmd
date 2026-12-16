@echo off
rem SPDX-License-Identifier: GPL-3.0-or-later
rem Copyright (C) 2026 Mahdi Yazdani
rem Builds NetTrain.exe with the C# compiler that ships with Windows (no SDK or Visual Studio needed).
setlocal
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
if not exist "%CSC%" set CSC=%WINDIR%\Microsoft.NET\Framework\v4.0.30319\csc.exe
cd /d "%~dp0"
set RES=/resource:fonts\Doto-Bold.ttf,NetTrain.Fonts.Doto-Bold.ttf /resource:fonts\SpaceGrotesk-Regular.ttf,NetTrain.Fonts.SpaceGrotesk-Regular.ttf ^
  /resource:fonts\SpaceGrotesk-Medium.ttf,NetTrain.Fonts.SpaceGrotesk-Medium.ttf /resource:fonts\SpaceMono-Regular.ttf,NetTrain.Fonts.SpaceMono-Regular.ttf ^
  /resource:assets\flags.png,NetTrain.Assets.flags.png /resource:assets\flags.txt,NetTrain.Assets.flags.txt
"%CSC%" /nologo /target:winexe /platform:anycpu /optimize+ /win32icon:src\app.ico /out:NetTrain.exe %RES% ^
  /r:System.dll /r:System.Core.dll /r:System.Drawing.dll /r:System.Windows.Forms.dll /r:System.Xml.dll /r:Microsoft.CSharp.dll ^
  src\*.cs
if errorlevel 1 (echo Build failed. & exit /b 1)
copy /y NetTrain.exe package\NetTrain.exe >nul
echo Built NetTrain.exe (also copied to package\ for the installer)
