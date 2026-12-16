// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;

namespace NetTrain
{
    // The fonts in fonts/ are embedded in the exe. At startup they're written to a temp folder and
    // registered twice: with GDI (AddFontResourceEx, private to this process) so TextRenderer can use
    // them, and with GDI+ (PrivateFontCollection) to get the FontFamily objects. If anything fails we
    // fall back to fonts every Windows PC has.
    static class Fonts
    {
        [DllImport("gdi32.dll", CharSet = CharSet.Unicode)]
        static extern int AddFontResourceEx(string file, uint flags, IntPtr reserved);

        const uint FR_PRIVATE = 0x10;

        static readonly List<PrivateFontCollection> keep = new List<PrivateFontCollection>();
        static bool loaded;

        static FontFamily dot, grotesk, groteskMedium, mono;

        // Loaded on first use, so it doesn't matter which one is asked for first.
        public static FontFamily Dot { get { Load(); return dot; } }
        public static FontFamily Grotesk { get { Load(); return grotesk; } }
        public static FontFamily GroteskMedium { get { Load(); return groteskMedium; } }
        public static FontFamily Mono { get { Load(); return mono; } }

        public static void Load()
        {
            if (loaded) return;
            loaded = true;
            dot = Family("Doto-Bold.ttf", "Segoe UI Semibold");
            grotesk = Family("SpaceGrotesk-Regular.ttf", "Segoe UI");
            groteskMedium = Family("SpaceGrotesk-Medium.ttf", "Segoe UI Semibold");
            mono = Family("SpaceMono-Regular.ttf", "Consolas");
        }

        static FontFamily Family(string file, string fallback)
        {
            try
            {
                string dir = Path.Combine(Path.GetTempPath(), "NetTrain-fonts");
                Directory.CreateDirectory(dir);
                string path = Path.Combine(dir, file);
                using (var res = typeof(Fonts).Assembly.GetManifestResourceStream("NetTrain.Fonts." + file))
                {
                    if (res == null) return Fallback(fallback);
                    if (!File.Exists(path) || new FileInfo(path).Length != res.Length)
                    {
                        try
                        {
                            using (var f = File.Create(path)) res.CopyTo(f);
                        }
                        catch (IOException)
                        {
                            // another running copy has it open; the existing file is fine
                        }
                    }
                }
                try { AddFontResourceEx(path, FR_PRIVATE, IntPtr.Zero); } catch { } // not available outside Windows
                var pfc = new PrivateFontCollection();
                pfc.AddFontFile(path);
                keep.Add(pfc);
                if (pfc.Families.Length == 0) return Fallback(fallback);
                // Mono (layout previews on Linux/macOS) only draws fonts it finds by name in fontconfig.
                if (Type.GetType("Mono.Runtime") != null)
                {
                    try { return new FontFamily(pfc.Families[0].Name); } catch { }
                }
                return pfc.Families[0];
            }
            catch
            {
                return Fallback(fallback);
            }
        }

        static FontFamily Fallback(string name)
        {
            try { return new FontFamily(name); }
            catch { return FontFamily.GenericSansSerif; }
        }

        public static Font Make(FontFamily family, float points)
        {
            if (family == null) return new Font(FontFamily.GenericSansSerif, points);
            try
            {
                var style = family.IsStyleAvailable(FontStyle.Regular) ? FontStyle.Regular
                          : family.IsStyleAvailable(FontStyle.Bold) ? FontStyle.Bold : FontStyle.Regular;
                return new Font(family, points, style);
            }
            catch
            {
                return new Font(FontFamily.GenericSansSerif, points);
            }
        }
    }
}
