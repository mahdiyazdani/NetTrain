// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Windows.Forms;
using Microsoft.Win32;

namespace NetTrain
{
    // Nothing OS-inspired palette: black (or off-white) and greys, with one red accent used sparingly.
    // Follows the Windows app theme (Settings > Personalization > Colors).
    class Theme
    {
        public Color Back, Surface, Text, Muted, Faint, Border, Hover, Accent, AccentText, BarOff, CheckBorder, Danger, ToggleOff;
        public bool Dark;

        public static readonly Color Red = Color.FromArgb(215, 25, 33);

        public static Theme Blend(Theme a, Theme b, float f)
        {
            return new Theme
            {
                Dark = f < 0.5f ? a.Dark : b.Dark,
                Back = Anim.Mix(a.Back, b.Back, f), Surface = Anim.Mix(a.Surface, b.Surface, f),
                Text = Anim.Mix(a.Text, b.Text, f), Muted = Anim.Mix(a.Muted, b.Muted, f),
                Faint = Anim.Mix(a.Faint, b.Faint, f), Border = Anim.Mix(a.Border, b.Border, f),
                Hover = Anim.Mix(a.Hover, b.Hover, f), Accent = Anim.Mix(a.Accent, b.Accent, f),
                AccentText = Anim.Mix(a.AccentText, b.AccentText, f), BarOff = Anim.Mix(a.BarOff, b.BarOff, f),
                CheckBorder = Anim.Mix(a.CheckBorder, b.CheckBorder, f), Danger = Anim.Mix(a.Danger, b.Danger, f),
                ToggleOff = Anim.Mix(a.ToggleOff, b.ToggleOff, f)
            };
        }

        public static Theme Detect()
        {
            bool dark = true; // dark by default, like Nothing OS
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = key == null ? null : key.GetValue("AppsUseLightTheme");
                    if (v is int && (int)v == 1) dark = false;
                }
            }
            catch
            {
            }

            return dark ? MakeDark() : MakeLight();
        }

        public static Theme MakeDark()
        {
                return new Theme
                {
                    Dark = true,
                    Back = Color.FromArgb(0, 0, 0),
                    Surface = Color.FromArgb(18, 18, 18),
                    Text = Color.FromArgb(255, 255, 255),
                    Muted = Color.FromArgb(140, 140, 140),
                    Faint = Color.FromArgb(48, 48, 48),
                    Border = Color.FromArgb(38, 38, 38),
                    Hover = Color.FromArgb(22, 22, 22),
                    Accent = Red,
                    AccentText = Color.White,
                    BarOff = Color.FromArgb(48, 48, 48),
                    CheckBorder = Color.FromArgb(90, 90, 90),
                    Danger = Color.FromArgb(255, 72, 72),
                    ToggleOff = Color.FromArgb(46, 46, 46)
                };
        }

        public static Theme MakeLight()
        {
            return new Theme
            {
                Back = Color.FromArgb(242, 242, 242),
                Surface = Color.FromArgb(255, 255, 255),
                Text = Color.FromArgb(0, 0, 0),
                Muted = Color.FromArgb(110, 110, 110),
                Faint = Color.FromArgb(212, 212, 212),
                Border = Color.FromArgb(222, 222, 222),
                Hover = Color.FromArgb(255, 255, 255),
                Accent = Red,
                AccentText = Color.White,
                BarOff = Color.FromArgb(212, 212, 212),
                CheckBorder = Color.FromArgb(150, 150, 150),
                Danger = Red,
                ToggleOff = Color.FromArgb(205, 205, 205)
            };
        }

        // Letter-spaced text for the small uppercase labels. Returns the width drawn.
        public static int DrawTracked(Graphics g, string text, Font f, int x, int y, Color c, float tracking)
        {
            int start = x;
            foreach (char ch in text)
            {
                string s = ch.ToString();
                Txt.DrawText(g, s, f, new Point(x, y), c, TextFormatFlags.NoPadding);
                x += Txt.MeasureText(g, s == " " ? "a" : s, f, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(tracking);
            }
            return x - start - (int)Math.Round(tracking);
        }

        public static int MeasureTracked(Graphics g, string text, Font f, float tracking)
        {
            int w = 0;
            foreach (char ch in text)
                w += Txt.MeasureText(g, ch == ' ' ? "a" : ch.ToString(), f, Size.Empty, TextFormatFlags.NoPadding).Width + (int)Math.Round(tracking);
            return w - (int)Math.Round(tracking);
        }

        public static GraphicsPath Rounded(RectangleF r, float radius)
        {
            var p = new GraphicsPath();
            float d = Math.Min(radius * 2, Math.Min(r.Width, r.Height));
            if (d <= 0.5f) { p.AddRectangle(r); return p; }
            p.AddArc(r.X, r.Y, d, d, 180, 90);
            p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90);
            p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure();
            return p;
        }

        public static void FillRounded(Graphics g, Color c, RectangleF r, float radius)
        {
            using (var b = new SolidBrush(c))
            using (var path = Rounded(r, radius))
                g.FillPath(b, path);
        }
    }

    // Text drawing through GDI+, which uses the embedded fonts directly (GDI's TextRenderer would have to
    // find them by name, and these open fonts don't name themselves consistently). Same call shapes as
    // TextRenderer so the drawing code reads the same.
    static class Txt
    {
        static readonly StringFormat tight = MakeFormat();

        static StringFormat MakeFormat()
        {
            var f = (StringFormat)StringFormat.GenericTypographic.Clone();
            f.FormatFlags |= StringFormatFlags.MeasureTrailingSpaces | StringFormatFlags.NoClip;
            return f;
        }

        static void Prepare(Graphics g)
        {
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
        }

        public static Size MeasureText(Graphics g, string text, Font font, Size unused, TextFormatFlags flags)
        {
            Prepare(g);
            var sz = g.MeasureString(string.IsNullOrEmpty(text) ? " " : text, font, PointF.Empty, tight);
            return new Size((int)Math.Ceiling(sz.Width), (int)Math.Ceiling(sz.Height));
        }

        public static void DrawText(Graphics g, string text, Font font, Point p, Color color, TextFormatFlags flags)
        {
            Prepare(g);
            using (var b = new SolidBrush(color)) g.DrawString(text, font, b, p, tight);
        }

        public static void DrawText(Graphics g, string text, Font font, Rectangle r, Color color, TextFormatFlags flags)
        {
            Prepare(g);
            // a box shorter than one line draws nothing at all in GDI+, so make sure a single line always fits
            if ((flags & TextFormatFlags.WordBreak) == 0)
            {
                int line = (int)Math.Ceiling(font.GetHeight(g)) + 2;
                if (r.Height < line) r = new Rectangle(r.X, r.Y, r.Width, line);
            }
            using (var f = (StringFormat)tight.Clone())
            using (var b = new SolidBrush(color))
            {
                f.FormatFlags &= ~StringFormatFlags.NoClip;
                if ((flags & TextFormatFlags.WordBreak) == 0) f.FormatFlags |= StringFormatFlags.NoWrap;
                if ((flags & TextFormatFlags.EndEllipsis) != 0) f.Trimming = StringTrimming.EllipsisCharacter;
                if ((flags & TextFormatFlags.HorizontalCenter) != 0) f.Alignment = StringAlignment.Center;
                if ((flags & TextFormatFlags.VerticalCenter) != 0) f.LineAlignment = StringAlignment.Center;
                g.DrawString(text, font, b, r, f);
            }
        }
    }

    static class Fmt
    {
        public static string Rate(double bytesPerSec)
        {
            double kb = bytesPerSec / 1024;
            if (kb < 1000) return kb.ToString("0") + " KB/s";
            double mb = kb / 1024;
            if (mb < 1000) return mb.ToString(mb >= 100 ? "0" : "0.0") + " MB/s";
            return (mb / 1024).ToString("0.0") + " GB/s";
        }

        // "131.0 MB" -> ("131.0", "MB"), for the big number with a small unit next to it.
        public static void Split(long b, out string number, out string unit)
        {
            string s = Bytes(b);
            int i = s.LastIndexOf(' ');
            number = s.Substring(0, i);
            unit = s.Substring(i + 1).ToUpperInvariant();
        }

        // "10 GB" rather than "10.0 GB" for round numbers (data limits)
        public static string Compact(long b)
        {
            string s = Bytes(b);
            return s.Replace(".0 ", " ");
        }

        public static string Bytes(long b)
        {
            if (b < 1024) return b == 1 ? "1 byte" : b + " bytes";
            string[] units = { "KB", "MB", "GB", "TB" };
            double v = b;
            int i = -1;
            while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
            return (v >= 100 ? v.ToString("0") : v.ToString("0.0")) + " " + units[i];
        }
    }

    static class Icons
    {
        static readonly Dictionary<string, Image> cache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);
        static Image fallback;

        public static Image For(string path)
        {
            Image img;
            if (cache.TryGetValue(path, out img)) return img;
            img = ShellIcon(path, 2); // 48 px from the shell's icon cache: sharp at 150% and up
            if (img == null)
            {
                try
                {
                    using (var ico = Icon.ExtractAssociatedIcon(path))
                        img = ico.ToBitmap();
                }
                catch
                {
                    img = null;
                }
            }
            if (img == null)
            {
                if (fallback == null) fallback = SystemIcons.Application.ToBitmap();
                img = fallback;
            }
            cache[path] = img;
            return img;
        }

        [System.Runtime.InteropServices.DllImport("shell32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        static extern IntPtr SHGetFileInfo(string path, uint attributes, ref SHFILEINFO info, uint size, uint flags);

        [System.Runtime.InteropServices.DllImport("shell32.dll", EntryPoint = "#727")]
        static extern int SHGetImageList(int list, ref Guid iid, out IntPtr imageList);

        [System.Runtime.InteropServices.DllImport("comctl32.dll")]
        static extern IntPtr ImageList_GetIcon(IntPtr imageList, int index, int flags);

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        static extern bool DestroyIcon(IntPtr icon);

        [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
        struct SHFILEINFO
        {
            public IntPtr hIcon;
            public int iIcon;
            public uint dwAttributes;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 260)] public string szDisplayName;
            [System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.ByValTStr, SizeConst = 80)] public string szTypeName;
        }

        // list 2 = SHIL_EXTRALARGE (48 px). Returns null if anything's unavailable (e.g. outside Windows).
        static Image ShellIcon(string path, int list)
        {
            try
            {
                var info = new SHFILEINFO();
                const uint SHGFI_SYSICONINDEX = 0x4000;
                if (SHGetFileInfo(path, 0, ref info, (uint)System.Runtime.InteropServices.Marshal.SizeOf(info), SHGFI_SYSICONINDEX) == IntPtr.Zero) return null;
                var iid = new Guid("46EB5926-582E-4017-9FDF-E8998DAA0950"); // IImageList
                IntPtr images;
                if (SHGetImageList(list, ref iid, out images) != 0 || images == IntPtr.Zero) return null;
                IntPtr h = ImageList_GetIcon(images, info.iIcon, 1); // ILD_TRANSPARENT
                if (h == IntPtr.Zero) return null;
                try
                {
                    using (var ico = Icon.FromHandle(h)) return ico.ToBitmap();
                }
                finally
                {
                    DestroyIcon(h);
                }
            }
            catch
            {
                return null;
            }
        }

        static readonly Dictionary<string, Image> grayCache = new Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        // App icons in greyscale, like a monochrome icon pack.
        public static Image Gray(string path)
        {
            Image img;
            if (grayCache.TryGetValue(path, out img)) return img;
            var src = For(path);
            var bmp = new Bitmap(src.Width, src.Height);
            using (var g = Graphics.FromImage(bmp))
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix(new[]
                {
                    new[] { 0.30f, 0.30f, 0.30f, 0, 0 },
                    new[] { 0.59f, 0.59f, 0.59f, 0, 0 },
                    new[] { 0.11f, 0.11f, 0.11f, 0, 0 },
                    new[] { 0f, 0, 0, 1, 0 },
                    new[] { 0f, 0, 0, 0, 1 }
                }));
                g.DrawImage(src, new Rectangle(0, 0, bmp.Width, bmp.Height), 0, 0, src.Width, src.Height, GraphicsUnit.Pixel, ia);
            }
            grayCache[path] = bmp;
            return bmp;
        }

        // NetTrain's train-front glyph on a 32x32 grid: body with a windshield and two headlights
        // cut out, plus two rails. Drawn from code so it stays crisp at every tray size.
        public static void DrawTrain(Graphics g, Color color, RectangleF area)
        {
            float s = Math.Min(area.Width, area.Height) / 32f;
            float ox = area.X + (area.Width - 32 * s) / 2, oy = area.Y + (area.Height - 32 * s) / 2;
            Func<float, float, float, float, RectangleF> R = (x, y, w, h) => new RectangleF(ox + x * s, oy + y * s, w * s, h * s);

            using (var path = new GraphicsPath(FillMode.Alternate))
            using (var b = new SolidBrush(color))
            {
                using (var body = Theme.Rounded(R(6.5f, 1.5f, 19, 22.5f), 5.5f * s)) path.AddPath(body, false);
                using (var glass = Theme.Rounded(R(9.8f, 5.6f, 12.4f, 8.2f), 2f * s)) path.AddPath(glass, false);
                path.AddEllipse(R(10.2f, 16.8f, 3.8f, 3.8f));
                path.AddEllipse(R(18f, 16.8f, 3.8f, 3.8f));
                g.FillPath(b, path);
            }
            using (var pen = new Pen(color, 2.6f * s))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                g.DrawLine(pen, ox + 11.5f * s, oy + 25.6f * s, ox + 8.2f * s, oy + 30f * s);
                g.DrawLine(pen, ox + 20.5f * s, oy + 25.6f * s, ox + 23.8f * s, oy + 30f * s);
            }
        }

        // App icon: the train in white on a dark tile, with a small red dot (the one accent).
        public static void DrawAppIcon(Graphics g, int size, Color tile, Color glyph)
        {
            Theme.FillRounded(g, tile, new RectangleF(0.5f, 0.5f, size - 1, size - 1), size * 0.22f);
            DrawTrain(g, glyph, new RectangleF(size * 0.17f, size * 0.19f, size * 0.66f, size * 0.66f));
            float d = size * 0.13f;
            using (var b = new SolidBrush(Theme.Red)) g.FillEllipse(b, size * 0.76f - d / 2, size * 0.2f - d / 2, d, d);
        }

        // Tray icon: the bare glyph. App icon: the glyph in white on a coloured tile.
        public static Icon Make(Color glyph, int size, Color tile)
        {
            using (var bmp = new Bitmap(size, size))
            {
                using (var g = Graphics.FromImage(bmp))
                {
                    g.SmoothingMode = SmoothingMode.AntiAlias;
                    g.Clear(Color.Transparent);
                    if (tile.IsEmpty)
                    {
                        DrawTrain(g, glyph, new RectangleF(0, 0, size, size));
                    }
                    else
                    {
                        DrawAppIcon(g, size, tile, glyph);
                    }
                }
                return Icon.FromHandle(bmp.GetHicon());
            }
        }

        // Light taskbar -> dark glyph, dark taskbar -> white glyph (that's the taskbar setting, not the app one).
        public static bool TaskbarIsLight()
        {
            try
            {
                using (var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize"))
                {
                    object v = key == null ? null : key.GetValue("SystemUsesLightTheme");
                    return v is int && (int)v == 1;
                }
            }
            catch
            {
                return false;
            }
        }

        public static readonly Color On = Theme.Red;
    }
}

namespace NetTrain
{
    // Frame-rate independent easing used by the flyout animations.
    static class Anim
    {
        public static float Ease(float cur, float target, float dt, float rate, ref bool moving, float snap)
        {
            float d = target - cur;
            if (Math.Abs(d) <= snap) return target;
            moving = true;
            return cur + d * (float)(1 - Math.Exp(-rate * dt));
        }

        public static double Ease(double cur, double target, float dt, float rate, ref bool moving, double snap)
        {
            double d = target - cur;
            if (Math.Abs(d) <= snap) return target;
            moving = true;
            return cur + d * (1 - Math.Exp(-rate * dt));
        }

        public static Color Mix(Color a, Color b, float t)
        {
            t = Math.Max(0, Math.Min(1, t));
            return Color.FromArgb(
                (int)(a.A + (b.A - a.A) * t), (int)(a.R + (b.R - a.R) * t),
                (int)(a.G + (b.G - a.G) * t), (int)(a.B + (b.B - a.B) * t));
        }

        public static Color Alpha(Color c, float t)
        {
            return Color.FromArgb((int)(c.A * Math.Max(0, Math.Min(1, t))), c);
        }
    }
}
