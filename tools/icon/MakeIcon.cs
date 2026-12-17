// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;

namespace NetTrain
{
    // Renders the app icon (src/app.ico) from the same drawing code the app uses.
    // tools/icon/make-icon.sh runs this, then packs the PNGs into an .ico.
    static class MakeIcon
    {
        static void Main(string[] args)
        {
            string dir = args.Length > 0 ? args[0] : ".";
            Directory.CreateDirectory(dir);
            foreach (int size in new[] { 16, 20, 24, 32, 40, 48, 64, 128, 256 })
            {
                using (var bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb))
                {
                    using (var g = Graphics.FromImage(bmp))
                    {
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.Clear(Color.Transparent);
                        Icons.DrawAppIcon(g, size, Color.FromArgb(10, 10, 10), Color.White);
                    }
                    bmp.Save(Path.Combine(dir, "icon-" + size + ".png"), ImageFormat.Png);
                }
            }
            // Tray previews on dark and light taskbars, off and on.
            using (var strip = new Bitmap(4 * 48, 48))
            {
                using (var g = Graphics.FromImage(strip))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    Color dark = Color.FromArgb(32, 32, 32), light = Color.FromArgb(238, 238, 238);
                    Color[] bg = { dark, dark, light, light };
                    Color[] fg = { Color.FromArgb(110, Color.White), Color.White, Color.FromArgb(110, 28, 28, 28), Icons.On }; // off, on, off (light), flash
                    for (int i = 0; i < 4; i++)
                    {
                        using (var b = new SolidBrush(bg[i])) g.FillRectangle(b, i * 48, 0, 48, 48);
                        Icons.DrawTrain(g, fg[i], new RectangleF(i * 48 + 8, 8, 32, 32));
                    }
                }
                strip.Save(Path.Combine(dir, "tray-preview.png"), ImageFormat.Png);
            }
        }
    }
}
