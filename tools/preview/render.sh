#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Renders the flyout (off, mid-animation, on) to flyout-preview.png using Mono on Linux/macOS.
# Layout check only: fonts differ from Windows and app icons are placeholders.
# Needs: mono-devel, and on Linux a display (e.g. xvfb-run).
set -euo pipefail
cd "$(dirname "$0")/../.."
res=()
for f in fonts/*.ttf; do res+=("-resource:$f,NetTrain.Fonts.$(basename "$f")"); done
for f in assets/*.png assets/*.txt; do [ -e "$f" ] && res+=("-resource:$f,NetTrain.Assets.$(basename "$f")"); done
mcs -langversion:5 -sdk:4.5 -define:PREVIEW -target:winexe -main:NetTrain.PreviewMain -out:/tmp/nettrain-preview.exe \
  -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Xml.dll -r:Microsoft.CSharp.dll \
  "${res[@]}" src/*.cs tools/preview/Preview.cs
mono /tmp/nettrain-preview.exe flyout-preview.png
echo "Wrote flyout-preview.png"
