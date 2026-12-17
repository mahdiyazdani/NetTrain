// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NetTrain
{
    // A borderless window in the flyout's style: uppercase mono title, close button, drag to move.
    class ThemedWindow : Form
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool ReleaseCapture();

        [DllImport("user32.dll")]
        static extern IntPtr SendMessage(IntPtr hwnd, int msg, IntPtr w, IntPtr l);

        protected readonly Theme t;
        protected readonly float k;
        protected const int Pad = 24;
        protected readonly Font titleFont, monoFont, smallMono, nameFont, bigFont, unitFont;
        readonly string title;
        Rectangle closeRect;

        protected int S(float v) { return (int)Math.Round(v * k); }
        protected int ContentTop { get { return S(58); } }

        public ThemedWindow(string title, int width, int height)
        {
            this.title = title.ToUpperInvariant();
            t = Theme.Detect();
            using (var g = CreateGraphics()) k = g.DpiX / 96f;
            Text = "NetTrain: " + title;
            FormBorderStyle = FormBorderStyle.None;
            StartPosition = FormStartPosition.CenterScreen;
            ShowInTaskbar = true;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = t.Back;
            ClientSize = new Size(S(width), S(height));
            titleFont = Fonts.Make(Fonts.Mono, 8.5f);
            monoFont = Fonts.Make(Fonts.Mono, 9f);
            smallMono = Fonts.Make(Fonts.Mono, 8f);
            nameFont = Fonts.Make(Fonts.GroteskMedium, 10.5f);
            bigFont = Fonts.Make(Fonts.Dot, 32f);
            unitFont = Fonts.Make(Fonts.Mono, 10f);
            try { Icon = Icons.Make(Color.White, 32, Color.FromArgb(10, 10, 10)); } catch { }
            KeyDown += (s, e) => { if (e.KeyCode == Keys.Escape) Close(); };
        }

        protected override CreateParams CreateParams
        {
            get
            {
                var cp = base.CreateParams;
                cp.ClassStyle |= 0x20000; // CS_DROPSHADOW
                return cp;
            }
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            try { int round = 2; DwmSetWindowAttribute(Handle, 33, ref round, 4); } catch { }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(t.Back);
            Theme.DrawTracked(g, title, titleFont, S(Pad), S(22), t.Muted, 1.5f * k);
            closeRect = new Rectangle(ClientSize.Width - S(Pad) - S(20), S(16), S(20), S(20));
            using (var pen = new Pen(t.Text, 1.5f * k))
            {
                int c = S(6);
                var r = closeRect;
                g.DrawLine(pen, r.X + c, r.Y + c, r.Right - c, r.Bottom - c);
                g.DrawLine(pen, r.Right - c, r.Y + c, r.X + c, r.Bottom - c);
            }
            using (var pen = new Pen(t.Border)) g.DrawRectangle(pen, 0, 0, ClientSize.Width - 1, ClientSize.Height - 1);
            PaintContent(g);
        }

        protected virtual void PaintContent(Graphics g) { }

        protected override void OnMouseDown(MouseEventArgs e)
        {
            base.OnMouseDown(e);
            if (e.Button != MouseButtons.Left) return;
            if (closeRect.Contains(e.Location)) { Close(); return; }
            if (e.Y < S(48))
            {
                ReleaseCapture();
                SendMessage(Handle, 0xA1 /* WM_NCLBUTTONDOWN */, (IntPtr)2 /* HTCAPTION */, IntPtr.Zero);
            }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            if (closeRect.Contains(e.Location) || IsHot(e.Location)) Cursor = Cursors.Hand;
            else Cursor = Cursors.Default;
        }

        protected virtual bool IsHot(Point p) { return false; }

        protected void DrawDots(Graphics g, float x, float y, float width, double fraction, Color on, Color off)
        {
            float d = S(3), pitch = S(5.5f);
            int n = (int)((width - d) / pitch) + 1;
            if (n < 1) return;
            double lit = Math.Max(0, Math.Min(1, fraction)) * n;
            if (fraction > 0 && lit < 1) lit = 1;
            using (var onB = new SolidBrush(on))
            using (var offB = new SolidBrush(off))
                for (int i = 0; i < n; i++)
                    g.FillEllipse(i < lit ? onB : offB, x + i * pitch, y, d, d);
        }

        protected static string Upper(string s) { return (s ?? "").ToUpperInvariant(); }
    }

    // A rounded, clickable pill: selected = solid, primary = red.
    class Pill : Control
    {
        readonly Theme t;
        public bool Selected, Primary;

        public Pill(Theme t, float k, string text)
        {
            this.t = t;
            Text = text;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer | ControlStyles.SupportsTransparentBackColor, true);
            BackColor = t.Back;
            Font = Fonts.Make(Fonts.Mono, 8.5f);
            Cursor = Cursors.Hand;
            using (var g = CreateGraphics())
            {
                var sz = Txt.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
                Size = new Size(sz.Width + (int)(28 * k), (int)(32 * k));
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(t.Back);
            Color fill = Primary ? t.Accent : Selected ? t.Text : t.Surface;
            Color text = Primary ? Color.White : Selected ? t.Back : t.Text;
            Theme.FillRounded(g, fill, new RectangleF(0.5f, 0.5f, Width - 1, Height - 1), Height / 2f);
            var sz = Txt.MeasureText(g, Text, Font, Size.Empty, TextFormatFlags.NoPadding);
            Txt.DrawText(g, Text, Font, new Point((Width - sz.Width) / 2, (Height - sz.Height) / 2), text, TextFormatFlags.NoPadding);
        }
    }

    // ---------------------------------------------------------------------------------------------

    // Set or remove a data limit for one network.
    class LimitForm : ThemedWindow
    {
        readonly AppController ctl;
        readonly Networks.Info net;
        readonly TextBox amount;
        readonly Pill mb, gb, day, month, save, remove, cancel;
        bool daily;
        string error;

        public LimitForm(AppController ctl, Networks.Info net) : base("Data limit", 380, 360)
        {
            this.ctl = ctl;
            this.net = net;
            var existing = ctl.LimitFor(net.Key);
            daily = existing != null && existing.Daily;
            bool inGb = existing == null || existing.Bytes >= 1024L * 1024 * 1024;
            double value = existing == null ? 10 : existing.Bytes / (inGb ? 1024.0 * 1024 * 1024 : 1024.0 * 1024);

            amount = new TextBox
            {
                BorderStyle = BorderStyle.None,
                BackColor = t.Surface,
                ForeColor = t.Text,
                Font = Fonts.Make(Fonts.Mono, 16f),
                Text = value.ToString("0.##", CultureInfo.CurrentCulture),
                Location = new Point(S(Pad) + S(14), S(132)),
                Width = S(110)
            };
            amount.TextChanged += (s, e) => { error = null; Invalidate(); };
            Controls.Add(amount);

            mb = AddPill("MB", S(Pad) + S(150), S(126));
            gb = AddPill("GB", mb.Right + S(8), S(126));
            mb.Selected = !inGb;
            gb.Selected = inGb;
            mb.Click += (s, e) => { mb.Selected = true; gb.Selected = false; mb.Invalidate(); gb.Invalidate(); };
            gb.Click += (s, e) => { gb.Selected = true; mb.Selected = false; mb.Invalidate(); gb.Invalidate(); };

            day = AddPill("PER DAY", S(Pad), S(186));
            month = AddPill("PER MONTH", day.Right + S(8), S(186));
            day.Selected = daily;
            month.Selected = !daily;
            day.Click += (s, e) => SetDaily(true);
            month.Click += (s, e) => SetDaily(false);

            save = AddPill("SAVE", S(Pad), ClientSize.Height - S(Pad) - S(32));
            save.Primary = true;
            save.Click += (s, e) => Save();
            cancel = AddPill("CANCEL", save.Right + S(8), save.Top);
            cancel.Click += (s, e) => Close();
            if (existing != null)
            {
                remove = AddPill("REMOVE LIMIT", 0, save.Top);
                remove.Left = ClientSize.Width - S(Pad) - remove.Width;
                remove.Click += (s, e) => { ctl.SetLimit(net.Key, 0, false); Close(); };
            }
            AcceptButton = null;
            amount.KeyDown += (s, e) => { if (e.KeyCode == Keys.Enter) { e.SuppressKeyPress = true; Save(); } };
        }

        Pill AddPill(string text, int x, int y)
        {
            var p = new Pill(t, k, text) { Location = new Point(x, y) };
            Controls.Add(p);
            return p;
        }

        void SetDaily(bool d)
        {
            daily = d;
            day.Selected = d;
            month.Selected = !d;
            day.Invalidate();
            month.Invalidate();
            Invalidate();
        }

        void Save()
        {
            double v;
            string text = amount.Text.Trim();
            if (!double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out v) &&
                !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out v) || v <= 0)
            {
                error = "ENTER AN AMOUNT ABOVE ZERO";
                Invalidate();
                return;
            }
            long bytes = (long)(v * (gb.Selected ? 1024.0 * 1024 * 1024 : 1024.0 * 1024));
            ctl.SetLimit(net.Key, bytes, daily);
            Close();
        }

        protected override void PaintContent(Graphics g)
        {
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            Txt.DrawText(g, net.Label, Fonts.Make(Fonts.GroteskMedium, 13f), new Point(S(Pad), ContentTop), t.Text, np);
            long used = ctl.Usage.For(daily ? Period.Today : Period.Month, net.Key).Values.Sum(a => a.Total);
            Theme.DrawTracked(g, "USED " + (daily ? "TODAY" : "THIS MONTH") + "  " + Upper(Fmt.Bytes(used)), smallMono, S(Pad), ContentTop + S(32), t.Muted, 1.2f * k);

            // box behind the amount
            Theme.FillRounded(g, t.Surface, new Rectangle(S(Pad), S(122), S(138), S(40)), S(10));

            string note = "YOU GET A NOTICE AT 80%. AT 100% NETTRAIN TURNS ON, SO ONLY CHECKED APPS CAN CONNECT, UNTIL YOU LEAVE THIS NETWORK OR THE " +
                          (daily ? "DAY" : "MONTH") + " ENDS.";
            Txt.DrawText(g, note, smallMono, new Rectangle(S(Pad), S(234), ClientSize.Width - S(Pad * 2), S(60)), t.Muted, TextFormatFlags.WordBreak);
            if (error != null) Theme.DrawTracked(g, error, smallMono, S(Pad), S(300), t.Danger, 1.2f * k);
        }
    }

    // ---------------------------------------------------------------------------------------------

    // Daily usage for the last 30 days, per network, with the top apps for a day or the whole range.
    class HistoryForm : ThemedWindow
    {
        const int Days = 30, DotRows = 14;
        readonly AppController ctl;
        string network;            // null = all networks
        int selected = -1;         // index into the 30 days, -1 = whole range
        int hover = -1;
        readonly List<KeyValuePair<Rectangle, string>> netPills = new List<KeyValuePair<Rectangle, string>>();
        Rectangle chart;
        readonly Timer refresh = new Timer { Interval = 5000 };

        public HistoryForm(AppController ctl) : base("History", 560, 620)
        {
            this.ctl = ctl;
            network = ctl.ViewNetwork;
            refresh.Tick += (s, e) => Invalidate();
            refresh.Start();
            FormClosed += (s, e) => refresh.Dispose();
        }

        DateTime DayAt(int i) { return DateTime.Today.AddDays(i - (Days - 1)); }

        protected override bool IsHot(Point p)
        {
            return netPills.Any(x => x.Key.Contains(p)) || ColumnAt(p) >= 0;
        }

        int ColumnAt(Point p)
        {
            if (!chart.Contains(p)) return -1;
            int i = (p.X - chart.X) * Days / Math.Max(1, chart.Width);
            return i >= 0 && i < Days ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = ColumnAt(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            foreach (var p in netPills)
                if (p.Key.Contains(e.Location)) { network = p.Value; Invalidate(); return; }
            int c = ColumnAt(e.Location);
            if (c >= 0) { selected = selected == c ? -1 : c; Invalidate(); }
        }

        protected override void PaintContent(Graphics g)
        {
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            int x0 = S(Pad), right = ClientSize.Width - S(Pad);

            // network pills
            netPills.Clear();
            var nets = new List<KeyValuePair<string, string>> { new KeyValuePair<string, string>(null, "ALL NETWORKS") };
            nets.AddRange(ctl.Usage.Networks().Take(6).Select(n => new KeyValuePair<string, string>(n.Key, Upper(n.Label))));
            int px = x0, py = ContentTop;
            foreach (var n in nets)
            {
                var sz = Txt.MeasureText(g, n.Value, smallMono, Size.Empty, np);
                int w = sz.Width + S(24);
                if (px + w > right) { px = x0; py += S(34); }
                var r = new Rectangle(px, py, w, S(26));
                bool sel = string.Equals(n.Key, network, StringComparison.OrdinalIgnoreCase);
                Theme.FillRounded(g, sel ? t.Text : t.Surface, r, r.Height / 2f);
                Txt.DrawText(g, n.Value, smallMono, new Point(r.X + S(12), r.Y + (r.Height - sz.Height) / 2), sel ? t.Back : t.Text, np);
                netPills.Add(new KeyValuePair<Rectangle, string>(r, n.Key));
                px += w + S(8);
            }

            // totals
            var totals = new long[Days];
            for (int i = 0; i < Days; i++) totals[i] = ctl.Usage.DayTotal(Usage.DateKey(DayAt(i)), network);
            long max = Math.Max(1, totals.Max());
            int show = hover >= 0 ? hover : selected;
            long big = show >= 0 ? totals[show] : totals.Sum();
            string num, unit;
            Fmt.Split(big, out num, out unit);
            int ty = py + S(44);
            Size ns = Txt.MeasureText(g, num, bigFont, Size.Empty, np);
            Txt.DrawText(g, num, bigFont, new Point(x0 - S(2), ty), t.Text, np);
            Size us = Txt.MeasureText(g, unit, unitFont, Size.Empty, np);
            Txt.DrawText(g, unit, unitFont, new Point(x0 + ns.Width + S(10), ty + ns.Height - us.Height - S(8)), t.Muted, np);
            string when = show >= 0 ? Upper(DayAt(show).ToString("ddd d MMM", CultureInfo.InvariantCulture)) : "LAST 30 DAYS";
            Theme.DrawTracked(g, when, smallMono, x0, ty + ns.Height + S(4), t.Muted, 1.5f * k);

            // chart: one dotted column per day
            int cy = ty + ns.Height + S(34);
            float pitch = S(6.5f), d = S(3.2f);
            chart = new Rectangle(x0, cy, right - x0, (int)(DotRows * pitch));
            float colW = chart.Width / (float)Days;
            for (int i = 0; i < Days; i++)
            {
                double lit = totals[i] / (double)max * DotRows;
                if (totals[i] > 0 && lit < 1) lit = 1;
                Color on = i == show ? t.Accent : t.Text;
                float cx = chart.X + i * colW + (colW - d) / 2;
                using (var onB = new SolidBrush(on))
                using (var offB = new SolidBrush(t.Faint))
                    for (int r = 0; r < DotRows; r++)
                        g.FillEllipse(r < lit ? onB : offB, cx, chart.Bottom - (r + 1) * pitch, d, d);
            }
            for (int i = Days - 1; i >= 0; i -= 7)
            {
                string label = Upper(DayAt(i).ToString("d MMM", CultureInfo.InvariantCulture));
                var sz = Txt.MeasureText(g, label, smallMono, Size.Empty, np);
                float cx = chart.X + i * colW + colW / 2 - sz.Width / 2f;
                cx = Math.Max(x0, Math.Min(right - sz.Width, cx));
                Txt.DrawText(g, label, smallMono, new Point((int)cx, chart.Bottom + S(8)), t.Muted, np);
            }

            // top apps for the day or the range
            int ly = chart.Bottom + S(40);
            var apps = (show >= 0 ? ctl.Usage.ForDay(Usage.DateKey(DayAt(show)), network)
                                  : ctl.Usage.ForRange(DayAt(0), DayAt(Days - 1), network))
                .Where(a => a.Value.Total > 0).OrderByDescending(a => a.Value.Total).Take(7).ToList();
            Theme.DrawTracked(g, "TOP APPS", smallMono, x0, ly, t.Muted, 1.5f * k);
            ly += S(26);
            if (apps.Count == 0) Txt.DrawText(g, "No usage recorded.", monoFont, new Point(x0, ly), t.Muted, np);
            long appMax = apps.Count > 0 ? Math.Max(1, apps[0].Value.Total) : 1;
            int amountCol = Txt.MeasureText(g, "000.0 MB", smallMono, Size.Empty, np).Width;
            foreach (var a in apps)
            {
                var img = Icons.For(a.Key);
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.DrawImage(img, new Rectangle(x0, ly, S(22), S(22)));
                int nx = x0 + S(34);
                Txt.DrawText(g, ctl.NameFor(a.Key), Fonts.Make(Fonts.Grotesk, 9.5f), new Rectangle(nx, ly, S(170), S(20)), t.Text,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                string amt = Upper(Fmt.Bytes(a.Value.Total));
                var aw = Txt.MeasureText(g, amt, smallMono, Size.Empty, np);
                Txt.DrawText(g, amt, smallMono, new Point(right - aw.Width, ly + S(3)), t.Text, np);
                float bx = nx + S(180);
                DrawDots(g, bx, ly + S(8), right - amountCol - S(14) - bx, a.Value.Total / (double)appMax, t.Text, t.Faint);
                ly += S(32);
            }
        }
    }

    // ---------------------------------------------------------------------------------------------

    // Which servers one app has talked to since NetTrain started. Click a row to copy it.
    class DomainsForm : ThemedWindow
    {
        readonly string path;
        readonly string appName;
        List<AppController.DomainUse> rows = new List<AppController.DomainUse>();
        int scroll, hover = -1, listTop;
        string copied;
        DateTime copiedUntil;
        readonly Timer refresh = new Timer { Interval = 2000 };

        int RowH { get { return S(44); } }

        public DomainsForm(AppController ctl, string path, string appName) : base("Domains", 460, 580)
        {
            this.path = path;
            this.appName = appName;
            rows = ctl.DomainsFor(path);
            refresh.Tick += (s, e) => { rows = ctl.DomainsFor(path); Invalidate(); };
            refresh.Start();
            FormClosed += (s, e) => refresh.Dispose();
        }

        protected override bool IsHot(Point p) { return RowAt(p) >= 0; }

        int RowAt(Point p)
        {
            if (p.Y < listTop || p.Y > ClientSize.Height - S(40)) return -1;
            int i = (p.Y - listTop + scroll) / RowH;
            return i >= 0 && i < rows.Count ? i : -1;
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int h = RowAt(e.Location);
            if (h != hover) { hover = h; Invalidate(); }
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            int max = Math.Max(0, rows.Count * RowH - (ClientSize.Height - S(40) - listTop));
            scroll = Math.Max(0, Math.Min(max, scroll - e.Delta / 120 * RowH));
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = RowAt(e.Location);
            if (i < 0) return;
            try
            {
                Clipboard.SetText(rows[i].Name);
                copied = rows[i].Name;
                copiedUntil = DateTime.Now.AddMilliseconds(1300);
                var t2 = new Timer { Interval = 1400 };
                t2.Tick += (s, a) => { t2.Stop(); t2.Dispose(); Invalidate(); };
                t2.Start();
            }
            catch
            {
            }
            Invalidate();
        }

        protected override void PaintContent(Graphics g)
        {
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            int x0 = S(Pad), right = ClientSize.Width - S(Pad);

            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(Icons.For(path), new Rectangle(x0, ContentTop, S(28), S(28)));
            Txt.DrawText(g, appName, Fonts.Make(Fonts.GroteskMedium, 13f), new Rectangle(x0 + S(40), ContentTop + S(2), right - x0 - S(40), S(26)), t.Text,
                TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
            int servers = rows.Count;
            Theme.DrawTracked(g, "SINCE NETTRAIN STARTED  \u00b7  " + servers + (servers == 1 ? " SERVER" : " SERVERS"), smallMono, x0, ContentTop + S(40), t.Muted, 1.2f * k);

            listTop = ContentTop + S(72);
            using (var b = new SolidBrush(t.Faint))
                for (float x = x0; x < right; x += S(6)) g.FillEllipse(b, x, listTop - S(10), S(2), S(2));

            if (rows.Count == 0)
                Txt.DrawText(g, "Nothing yet. Servers show up here once the app uses the network.", monoFont,
                    new Rectangle(x0, listTop + S(10), right - x0, S(60)), t.Muted, TextFormatFlags.WordBreak);
            long max = rows.Count > 0 ? Math.Max(1, rows[0].Bytes) : 1;
            int amountCol = Txt.MeasureText(g, "000.0 MB", smallMono, Size.Empty, np).Width;
            for (int i = 0; i < rows.Count; i++)
            {
                int y = listTop + i * RowH - scroll;
                if (y < listTop || y + RowH > ClientSize.Height - S(44)) continue; // only whole rows inside the list area
                var r = rows[i];
                if (i == hover) Theme.FillRounded(g, t.Hover, new Rectangle(S(10), y + S(2), ClientSize.Width - S(20), RowH - S(4)), S(12));
                bool justCopied = copied == r.Name && DateTime.Now < copiedUntil;
                string label = justCopied ? "COPIED" : r.Name;
                Color c = justCopied ? t.Accent : r.IsName ? t.Text : t.Muted;
                Txt.DrawText(g, label, monoFont, new Rectangle(x0, y + S(4), right - x0 - amountCol - S(12), S(26)), c,
                    TextFormatFlags.EndEllipsis | TextFormatFlags.SingleLine);
                string amt = Upper(Fmt.Bytes(r.Bytes));
                var aw = Txt.MeasureText(g, amt, smallMono, Size.Empty, np);
                Txt.DrawText(g, amt, smallMono, new Point(right - aw.Width, y + S(7)), t.Text, np);
                DrawDots(g, x0, y + S(28), right - x0, r.Bytes / (double)max, t.Text, t.Faint);
            }

            string foot = Traffic.DnsNames ? "CLICK A ROW TO COPY IT. GREY = NO NAME FOUND."
                                           : "NO DOMAIN NAMES ON THIS PC, SO THESE ARE IP ADDRESSES. CLICK TO COPY.";
            Txt.DrawText(g, foot, smallMono, new Rectangle(x0, ClientSize.Height - S(40), right - x0, S(36)), t.Muted, TextFormatFlags.WordBreak);
        }
    }
}
