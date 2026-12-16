#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Builds NetTrain.exe on Linux/macOS with Mono (same output as build.cmd on Windows).
set -euo pipefail
cd "$(dirname "$0")/.."
res=()
for f in fonts/*.ttf; do res+=("-resource:$f,NetTrain.Fonts.$(basename "$f")"); done
for f in assets/*.png assets/*.txt; do [ -e "$f" ] && res+=("-resource:$f,NetTrain.Assets.$(basename "$f")"); done
mcs -langversion:5 -sdk:4.5 -target:winexe -platform:anycpu -optimize+ -win32icon:src/app.ico -out:"${1:-NetTrain.exe}" \
  -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Xml.dll -r:Microsoft.CSharp.dll \
  "${res[@]}" src/*.cs
