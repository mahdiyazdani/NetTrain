#!/usr/bin/env bash
# SPDX-License-Identifier: GPL-3.0-or-later
# Copyright (C) 2026 Mahdi Yazdani
# Regenerates src/app.ico from Icons.DrawTrain (Mono + Python Pillow).
set -euo pipefail
cd "$(dirname "$0")/../.."
out=$(mktemp -d)
mcs -langversion:5 -sdk:4.5 -target:exe -main:NetTrain.MakeIcon -out:"$out/makeicon.exe" \
  -r:System.dll -r:System.Core.dll -r:System.Drawing.dll -r:System.Windows.Forms.dll -r:System.Xml.dll -r:Microsoft.CSharp.dll \
  src/*.cs tools/icon/MakeIcon.cs
mono "$out/makeicon.exe" "$out"
python3 - "$out" <<'PY'
import sys
from PIL import Image
d = sys.argv[1]
sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256]
imgs = [Image.open(f"{d}/icon-{s}.png").convert("RGBA") for s in sizes]
imgs[-1].save("src/app.ico", format="ICO", sizes=[(s, s) for s in sizes], append_images=imgs[:-1])
PY
cp "$out/tray-preview.png" "$out/icon-256.png" . 2>/dev/null || true
echo "Wrote src/app.ico (previews: tray-preview.png, icon-256.png)"
