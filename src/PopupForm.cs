// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

namespace NetTrain
{
    // The tray flyout: on/off switch, total data, period picker, "..." menu, and the app list.
    // Everything that changes eases toward its new value (see Anim), driven by one timer that
    // only runs while something is still moving.
    class PopupForm : Form
    {
        [DllImport("dwmapi.dll")]
        static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

        [DllImport("user32.dll")]
        static extern bool SetForegroundWindow(IntPtr hwnd);

        [DllImport("user32.dll")]
        static extern bool RegisterHotKey(IntPtr hwnd, int id, int modifiers, int key);

        [DllImport("user32.dll")]
        static extern bool UnregisterHotKey(IntPtr hwnd, int id);

        const int WM_HOTKEY = 0x0312, MOD_ALT = 1, MOD_CONTROL = 2, MOD_NOREPEAT = 0x4000;
        public const string HotkeyText = "Ctrl+Alt+N";
        public bool HotkeyRegistered;

        readonly TrayContext tray;
        AppController Ctl { get { return tray.Ctl; } }
        Theme t;
        readonly float k;
        readonly AppList list;
        readonly Font bigFont, unitFont, periodFont, footFont;
        Rectangle toggleRect, periodRect, moreRect, ipRect;
        DateTime copiedUntil = DateTime.MinValue;
        float copiedFade;
        public DateTime HiddenAt = DateTime.MinValue;
        bool modal; // a dialog we opened is showing; don't treat that as "clicked away"

        // animation state
        readonly Timer anim = new Timer { Interval = 15 };
        readonly Stopwatch clock = Stopwatch.StartNew();
        long lastTick;
        float knob = -1;        // 0 = off, 1 = on
        float lockFade;         // 1 while the switch is busy / cooling down
        Theme themeFrom, themeTo; // cross-fade when Windows switches between light and dark
        float themeFade = 1;
        double totalShown, downShown, upShown;
        float heightShown;
        int targetHeight;
        bool anchoredBottom = true;

        int S(float v) { return (int)Math.Round(v * k); }

        const int HeaderH = 164, FooterH = 40, RowH = 60, Pad = 24;

        public PopupForm(TrayContext tray)
        {
            this.tray = tray;
            t = Theme.Detect();
            using (var g = CreateGraphics()) k = g.DpiX / 96f;

            Text = "NetTrain";
            FormBorderStyle = FormBorderStyle.None;
            ShowInTaskbar = false;
            TopMost = true;
            StartPosition = FormStartPosition.Manual;
            KeyPreview = true;
            DoubleBuffered = true;
            BackColor = t.Back;
            Width = S(380);
            Height = S(HeaderH + FooterH + RowH * 4);
            heightShown = targetHeight = Height;

            bigFont = Fonts.Make(Fonts.Dot, 40f);
            unitFont = Fonts.Make(Fonts.Mono, 11f);
            periodFont = Fonts.Make(Fonts.Mono, 8.5f);
            footFont = Fonts.Make(Fonts.Mono, 8f);

            list = new AppList(this, t, k, S(RowH));
            list.Location = new Point(S(1), S(HeaderH));
            Controls.Add(list);
            LayoutList();

            anim.Tick += (s, e) => Step();
            Deactivate += (s, e) => { if (!modal) HideNow(); };
            KeyDown += (s, e) =>
            {
                if (e.KeyCode == Keys.Escape) HideNow();
                else if (e.KeyCode == Keys.Z && e.Control) RunUndo();
            };
        }

        public TrayContext Tray { get { return tray; } }

        // Called when Windows switches light/dark: fade from the colours on screen to the new ones.
        public void ApplyTheme(Theme next)
        {
            if (next.Dark == t.Dark && themeFade >= 1) return;
            themeFrom = t;
            themeTo = next;
            themeFade = Visible ? 0 : 1;
            if (!Visible) SetTheme(next);
            Kick();
        }

        void SetTheme(Theme next)
        {
            t = next;
            BackColor = t.Back;
            list.SetTheme(t);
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
            try
            {
                int round = 2; // DWMWA_WINDOW_CORNER_PREFERENCE = DWMWCP_ROUND (Windows 11; ignored on 10)
                DwmSetWindowAttribute(Handle, 33, ref round, 4);
            }
            catch
            {
            }
            try { HotkeyRegistered = RegisterHotKey(Handle, 1, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT, (int)Keys.N); }
            catch { HotkeyRegistered = false; }
        }

        protected override void OnHandleDestroyed(EventArgs e)
        {
            try { UnregisterHotKey(Handle, 1); } catch { }
            base.OnHandleDestroyed(e);
        }

        protected override void WndProc(ref Message m)
        {
            if (m.Msg == WM_HOTKEY)
            {
                tray.TogglePopupFromHotkey();
                return;
            }
            base.WndProc(ref m);
        }

        public void HideNow()
        {
            if (!Visible) return;
            Hide();
            HiddenAt = DateTime.Now;
            anim.Stop();
        }

        void LayoutList()
        {
            list.Size = new Size(Width - S(2), Math.Max(S(RowH), Height - S(HeaderH) - FooterHeight));
        }

        // ---------- undo bar ----------

        const int UndoSeconds = 8;
        string undoText;
        Action undoAction;
        DateTime undoUntil;
        Rectangle undoRect;

        public void ShowUndo(string text, Action undo)
        {
            undoText = text;
            undoAction = undo;
            undoUntil = DateTime.Now.AddSeconds(UndoSeconds);
            RefreshView();
        }

        bool UndoActive { get { return undoAction != null && DateTime.Now < undoUntil; } }

        void RunUndo()
        {
            if (!UndoActive) return;
            var a = undoAction;
            undoAction = null;
            try { a(); }
            catch (Exception ex) { tray.ShowError("Couldn't undo.", ex); }
            tray.RefreshNow();
            RefreshView();
        }

        // ---------- animation ----------

        public void Kick()
        {
            if (!Visible || anim.Enabled) return;
            lastTick = clock.ElapsedMilliseconds;
            anim.Start();
        }

        void Step()
        {
            long now = clock.ElapsedMilliseconds;
            float dt = Math.Min(0.05f, (now - lastTick) / 1000f);
            lastTick = now;

            bool moving = false;
            if (themeFade < 1)
            {
                themeFade = Anim.Ease(themeFade, 1f, dt, 6f, ref moving, 0.004f);
                SetTheme(themeFade >= 1 ? themeTo : Theme.Blend(themeFrom, themeTo, themeFade));
                Invalidate();
            }
            knob = Anim.Ease(knob, Ctl.ShownTripMode ? 1f : 0f, dt, 12f, ref moving, 0.002f);
            lockFade = Anim.Ease(lockFade, tray.SwitchLocked ? 1f : 0f, dt, 10f, ref moving, 0.01f);
            bool copied = DateTime.Now < copiedUntil;
            copiedFade = Anim.Ease(copiedFade, copied ? 1f : 0f, dt, 12f, ref moving, 0.01f);
            if (copied) moving = true;
            if (tray.SwitchLocked) moving = true; // keep ticking so the unlock fades in on time
            if (undoAction != null)
            {
                if (UndoActive) moving = true;
                else { undoAction = null; RefreshView(); }  // undo window over: shrink the footer away
            }
            totalShown = Anim.Ease(totalShown, list.Items.Sum(a => (double)a.Bytes), dt, 8f, ref moving, 0.5);
            downShown = Anim.Ease(downShown, list.Items.Sum(a => a.DownRate), dt, 5f, ref moving, 8);
            upShown = Anim.Ease(upShown, list.Items.Sum(a => a.UpRate), dt, 5f, ref moving, 8);

            bool resized = false;
            heightShown = Anim.Ease(heightShown, targetHeight, dt, 14f, ref resized, 0.5f);
            if (resized || (int)Math.Round(heightShown) != Height) ApplyHeight((int)Math.Round(heightShown));

            bool listMoving = list.Step(dt);
            if (resized) Invalidate();
            else if (moving) Invalidate(new Rectangle(0, 0, Width, S(HeaderH)));
            if (!moving && !resized && !listMoving) anim.Stop();
        }

        void ApplyHeight(int h)
        {
            if (h == Height) return;
            if (anchoredBottom && Visible) SetBounds(Left, Bottom - h, Width, h);
            else Height = h;
            LayoutList();
        }

        // ---------- data ----------

        List<AppEntry> Items()
        {
            var cmp = StringComparer.OrdinalIgnoreCase;
            string self = Application.ExecutablePath;
            return Ctl.Apps.Values
                .Where(a => !cmp.Equals(a.Path, self) && !Ctl.IsHidden(a.Path))
                .Where(a => a.Bytes > 0 || a.HasNet
                         || Ctl.AlwaysBlocked.Contains(a.Path) || Ctl.TripAllow.Contains(a.Path)
                         || Ctl.S.ExtraApps.Contains(a.Path, cmp)
                         || (!Ctl.S.ShowOnlyNetworkApps && a.Running))
                // 1. allowed apps moving data right now, 2. blocked apps that keep trying, 3. the rest
                .OrderBy(a => Tier(a))
                .ThenByDescending(a => Tier(a) == 0 ? a.DownRate + a.UpRate : 0)   // busiest first
                .ThenByDescending(a => Tier(a) == 1 ? RecentBlockTicks(a.Path) : 0) // latest attempt first
                .ThenByDescending(a => a.Bytes)
                .ThenBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
        }

        int Tier(AppEntry a)
        {
            if (Ctl.IsAllowed(a) && Ctl.RecentlyActive(a.Path)) return 0;
            DateTime when;
            if (Ctl.RecentlyBlocked(a.Path, out when)) return 1;
            return 2;
        }

        long RecentBlockTicks(string path)
        {
            DateTime when;
            return Ctl.RecentlyBlocked(path, out when) ? when.Ticks : 0;
        }

        public void RefreshView()
        {
            var items = Items();
            list.SetItems(items);
            if (knob < 0) knob = Ctl.ShownTripMode ? 1 : 0;

            int want = S(HeaderH) + FooterHeight + S(RowH) * Math.Max(3, items.Count) + S(6);
            Rectangle wa = Screen.FromControl(this).WorkingArea;
            targetHeight = Math.Min(want, Math.Min(S(640), wa.Height - S(24)));
            if (!Visible)
            {
                heightShown = targetHeight;
                ApplyHeight(targetHeight);
            }
            LayoutList(); // a warning footer may have appeared or gone
            Invalidate();
            Kick();
        }

        public void ShowNear(bool atCursor)
        {
            RefreshView();
            Point c = atCursor ? Cursor.Position : new Point(int.MaxValue / 2, int.MaxValue / 2);
            Screen scr = atCursor ? Screen.FromPoint(c) : Screen.PrimaryScreen;
            Rectangle wa = scr.WorkingArea, b = scr.Bounds;
            int gap = S(12);
            int x = wa.Right - Width - gap, y = wa.Bottom - Height - gap;
            anchoredBottom = true;

            if (wa.Top > b.Top) { y = wa.Top + gap; anchoredBottom = false; } // taskbar at the top
            else if (wa.Left > b.Left) x = wa.Left + gap;                      // taskbar on the left
            if (atCursor && (wa.Bottom < b.Bottom || wa.Top > b.Top))
                x = Math.Max(wa.Left + gap, Math.Min(c.X - Width / 2, wa.Right - Width - gap));

            Location = new Point(x, y);
            Show();
            Activate();
            SetForegroundWindow(Handle);
            list.Focus();
            Kick();
        }

        // ---------- painting ----------

        string PeriodLabel()
        {
            switch (Ctl.Period)
            {
                case Period.Live: return "Live monitor";
                case Period.Today: return "Today";
                case Period.Month: return "This month";
                default: return "This session";
            }
        }

        // Only real problems get a footer; there's no tip text.
        string ShortPeriodLabel()
        {
            switch (Ctl.Period)
            {
                case Period.Live: return "Live";
                case Period.Today: return "Today";
                case Period.Month: return "Month";
                default: return "Session";
            }
        }

        string FooterText(out Color color)
        {
            bool on = Ctl.ShownTripMode;
            color = t.Danger;
            if (tray.Warning != null) return tray.Warning;
            if (Traffic.Error != null) { color = t.Muted; return Traffic.Error; }
            return null;
        }

        int FooterHeight
        {
            get
            {
                Color c;
                return FooterText(out c) != null || UndoActive ? S(FooterH) : S(10);
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.Clear(t.Back);
            float kn = Math.Max(0, knob);

            // switch (top left) and "..." (top right)
            toggleRect = new Rectangle(S(Pad), S(22), S(48), S(26));
            Color track = Anim.Mix(t.ToggleOff, t.Accent, kn);
            track = Anim.Mix(track, t.Back, 0.4f * lockFade); // a little faded while it can't be clicked
            Theme.FillRounded(g, track, toggleRect, toggleRect.Height / 2f);
            int knobD = toggleRect.Height - S(6);
            float kx = toggleRect.X + S(3) + (toggleRect.Width - knobD - S(6)) * kn;
            using (var b = new SolidBrush(Anim.Mix(t.Dark ? t.Muted : Color.White, Color.White, kn)))
                g.FillEllipse(b, kx, toggleRect.Y + S(3), knobD, knobD);

            moreRect = new Rectangle(Width - S(Pad) - S(28), S(21), S(28), S(28));
            using (var pen = new Pen(t.Faint, 1.4f * k)) g.DrawEllipse(pen, moreRect);
            using (var b = new SolidBrush(t.Text))
                for (int i = -1; i <= 1; i++)
                    g.FillEllipse(b, moreRect.X + moreRect.Width / 2f + i * S(6) - S(1.5f), moreRect.Y + moreRect.Height / 2f - S(1.5f), S(3), S(3));

            DrawIpPill(g);

            // big dot-matrix total with a small unit
            string num, unit;
            Fmt.Split((long)Math.Round(totalShown), out num, out unit);
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            Size ns = Txt.MeasureText(g, num, bigFont, Size.Empty, np);
            Txt.DrawText(g, num, bigFont, new Point(S(Pad) - S(2), S(62)), t.Text, np);
            Size us = Txt.MeasureText(g, unit, unitFont, Size.Empty, np);
            int unitY = S(62) + ns.Height - us.Height - S(10);
            Txt.DrawText(g, unit, unitFont, new Point(S(Pad) + ns.Width + S(10), unitY), t.Muted, np);
            Size rs = Txt.MeasureText(g, "0", periodFont, Size.Empty, np);
            AppList.DrawRates(g, this, t, periodFont, downShown, upShown, Width - S(Pad), unitY + us.Height - rs.Height - S(1), k);

            // period picker (left) and total live speed (right)
            int py = S(130);
            // period and network, e.g. "TODAY · MY HOTSPOT", with the whole row to itself
            int maxLabel = Width - S(Pad) * 2 - S(30);

            // data limit for the network being shown: "62% OF 10 GB/MO" on the right, and the divider fills up
            var limit = Ctl.ViewNetwork != null ? Ctl.LimitFor(Ctl.ViewNetwork) : null;
            double limitShare = -1;
            if (limit != null && limit.Bytes > 0)
            {
                limitShare = Ctl.UsedForLimit(limit) / (double)limit.Bytes;
                string lt = Math.Min(999, (int)Math.Floor(limitShare * 100)) + "% OF " + Fmt.Compact(limit.Bytes).ToUpperInvariant();
                int ltw = Theme.MeasureTracked(g, lt, periodFont, 1.2f * k);
                Theme.DrawTracked(g, lt, periodFont, Width - S(Pad) - ltw, py, limitShare >= 0.8 ? t.Accent : t.Muted, 1.2f * k);
                maxLabel -= ltw + S(12);
            }
            // full period name if it fits, otherwise the short one, then shorten the network name
            string label = (PeriodLabel() + "  \u00b7  " + Ctl.ViewNetworkLabel).ToUpperInvariant();
            if (Theme.MeasureTracked(g, label, periodFont, 1.5f * k) > maxLabel)
                label = (ShortPeriodLabel() + "  \u00b7  " + Ctl.ViewNetworkLabel).ToUpperInvariant();
            while (label.Length > 8 && Theme.MeasureTracked(g, label, periodFont, 1.5f * k) > maxLabel)
                label = label.Substring(0, label.Length - 4) + "...";
            int lw = Theme.DrawTracked(g, label, periodFont, S(Pad), py, t.Muted, 1.5f * k);
            Size ls = Txt.MeasureText(g, "A", periodFont, Size.Empty, np);
            int cx = S(Pad) + lw + S(10), cy = py + ls.Height / 2;
            using (var pen = new Pen(t.Muted, 1.3f * k))
            {
                g.DrawLines(pen, new[] { new Point(cx - S(3), cy - S(1)), new Point(cx, cy - S(4)), new Point(cx + S(3), cy - S(1)) });
                g.DrawLines(pen, new[] { new Point(cx - S(3), cy + S(2)), new Point(cx, cy + S(5)), new Point(cx + S(3), cy + S(2)) });
            }
            periodRect = new Rectangle(S(Pad) - S(6), py - S(6), lw + S(26), ls.Height + S(12));

            // dotted divider; with a data limit it doubles as the progress line
            using (var off = new SolidBrush(t.Faint))
            using (var on = new SolidBrush(limitShare >= 0.8 ? t.Accent : t.Text))
            {
                float x0 = S(Pad), x1 = Width - S(Pad);
                for (float x = x0; x < x1; x += S(6))
                {
                    bool lit = limitShare > 0 && (x - x0) / (x1 - x0) < limitShare;
                    g.FillEllipse(lit ? on : off, x, S(HeaderH) - S(8), S(2), S(2));
                }
            }

            // footer: the undo bar, or a warning when something needs attention
            Color footColor;
            string foot = FooterText(out footColor);
            undoRect = Rectangle.Empty;
            if (UndoActive)
            {
                int fy = Height - S(FooterH) + S(12);
                const string undo = "UNDO";
                int uw = Theme.MeasureTracked(g, undo, periodFont, 1.5f * k);
                int ux = Width - S(Pad) - uw;
                Theme.DrawTracked(g, undo, periodFont, ux, fy, t.Accent, 1.5f * k);
                undoRect = new Rectangle(ux - S(10), fy - S(8), uw + S(20), S(28));
                string undoLabel = undoText;
                int maxW = ux - S(Pad) - S(16);
                while (undoLabel.Length > 4 && Theme.MeasureTracked(g, undoLabel, periodFont, 1.5f * k) > maxW)
                    undoLabel = undoLabel.Substring(0, undoLabel.Length - 4) + "...";
                Theme.DrawTracked(g, undoLabel, periodFont, S(Pad), fy, t.Muted, 1.5f * k);
                // countdown as a shrinking dotted line above the bar
                float left = (float)((undoUntil - DateTime.Now).TotalSeconds / UndoSeconds);
                using (var b = new SolidBrush(t.Faint))
                    for (float x = S(Pad); x < S(Pad) + (Width - S(Pad * 2)) * left; x += S(6))
                        g.FillEllipse(b, x, Height - S(FooterH), S(2), S(2));
                foot = null;
            }
            if (foot != null)
                Txt.DrawText(g, foot, footFont, new Rectangle(S(Pad), Height - S(FooterH), Width - S(Pad * 2), S(FooterH) - S(6)), footColor,
                    TextFormatFlags.WordBreak | TextFormatFlags.VerticalCenter | TextFormatFlags.Left | TextFormatFlags.EndEllipsis);

            using (var pen = new Pen(t.Border)) g.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
        }

        // Public IP with its country flag, between the switch and the "..." button. Click to copy.
        void DrawIpPill(Graphics g)
        {
            ipRect = Rectangle.Empty;
            if (!Ctl.S.ShowPublicIp) return;
            var ip = tray.Ip;
            if (ip == null) return; // nothing until we know it; the lookup never gets in the way
            string text = ip.Ip;

            const TextFormatFlags np = TextFormatFlags.NoPadding;
            Image flag = ip != null ? Flags.For(ip.Country) : null;
            int left = toggleRect.Right + S(12), right = moreRect.X - S(12);
            int flagW = flag != null ? S(16) : 0, gap = flag != null ? S(7) : 0, padX = S(11), h = S(26);
            int maxText = right - left - padX * 2 - flagW - gap;
            string shown = text;
            while (shown.Length > 6 && Txt.MeasureText(g, shown, periodFont, Size.Empty, np).Width > maxText)
                shown = shown.Substring(0, shown.Length - 4) + "..."; // long IPv6 addresses
            Size ts = Txt.MeasureText(g, shown, periodFont, Size.Empty, np);
            int w = padX * 2 + flagW + gap + ts.Width;
            int x = left + (right - left - w) / 2, y = toggleRect.Y + (toggleRect.Height - h) / 2;
            ipRect = new Rectangle(x, y, w, h);

            Theme.FillRounded(g, t.Surface, ipRect, h / 2f);
            if (flag != null)
            {
                var fr = new RectangleF(x + padX, y + (h - S(12)) / 2f, flagW, S(12));
                using (var clip = Theme.Rounded(fr, S(2f)))
                {
                    var old = g.Clip;
                    g.SetClip(clip);
                    g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                    g.DrawImage(flag, fr);
                    g.Clip = old;
                }
            }
            var tp = new Point(x + padX + flagW + gap, y + (h - ts.Height) / 2);
            Color normal = tray.IpOffline ? t.Muted : t.Text; // last known IP, dimmed if the latest check failed
            Txt.DrawText(g, shown, periodFont, tp, Anim.Mix(normal, t.Surface, copiedFade), np);
            if (copiedFade > 0.01f)
            {
                const string done = "COPIED";
                int dw = Theme.MeasureTracked(g, done, periodFont, 1.5f * k);
                Theme.DrawTracked(g, done, periodFont, tp.X + (ts.Width - dw) / 2, tp.Y, Anim.Mix(t.Surface, t.Accent, copiedFade), 1.5f * k);
            }
        }

        public void PulseRow(string path)
        {
            list.Pulse(path);
        }

        public void ShowCopied()
        {
            copiedUntil = DateTime.Now.AddMilliseconds(1300);
            Kick();
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            bool hot = ipRect.Contains(e.Location) || (toggleRect.Contains(e.Location) && !tray.SwitchLocked) || periodRect.Contains(e.Location) || moreRect.Contains(e.Location)
                       || undoRect.Contains(e.Location);
            Cursor = hot ? Cursors.Hand : Cursors.Default;
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            if (e.Button != MouseButtons.Left) return;
            if (toggleRect.Contains(e.Location)) { tray.ToggleTrip(); Kick(); }
            else if (undoRect.Contains(e.Location)) RunUndo();
            else if (ipRect.Contains(e.Location)) tray.CopyIp();
            else if (periodRect.Contains(e.Location)) PeriodMenu().Show(this, new Point(periodRect.X, periodRect.Bottom));
            else if (moreRect.Contains(e.Location)) MoreMenu().Show(this, new Point(moreRect.Right, moreRect.Bottom), ToolStripDropDownDirection.BelowLeft);
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            list.ScrollBy(e.Delta);
        }

        // ---------- menus ----------

        ContextMenuStrip PeriodMenu()
        {
            var m = Menus.New();
            AddPeriod(m, "Live monitor", Period.Live, "Session totals, with the busiest apps right now at the top");
            AddPeriod(m, "This session", Period.Session, "Since NetTrain was last turned on (or started)");
            AddPeriod(m, "Today", Period.Today, null);
            AddPeriod(m, "This month", Period.Month, null);

            // which network's usage to show
            m.Items.Add(new ToolStripSeparator());
            string current = Ctl.PrimaryNet != null ? Ctl.PrimaryNet.Label : "no network";
            AddNetwork(m, "Current network (" + current + ")", "");
            AddNetwork(m, "All networks", "*");
            var known = Ctl.Usage.Networks();
            if (known.Count > 0) m.Items.Add(new ToolStripSeparator());
            foreach (var n in known) AddNetwork(m, n.Label, n.Key);
            return m;
        }

        void AddNetwork(ContextMenuStrip m, string text, string key)
        {
            var item = new ToolStripMenuItem(text) { Checked = string.Equals(Ctl.S.UsageNetwork, key, StringComparison.OrdinalIgnoreCase) };
            item.Click += (s, e) =>
            {
                Ctl.S.UsageNetwork = key; // remembered for next time
                try { Ctl.S.Save(); } catch { }
                tray.RefreshNow();
                Kick();
            };
            m.Items.Add(item);
        }

        void AddPeriod(ContextMenuStrip m, string text, Period p, string tip)
        {
            var item = new ToolStripMenuItem(text) { Checked = Ctl.Period == p };
            item.Click += (s, e) =>
            {
                Ctl.Period = p;
                Ctl.S.Period = p; // remembered for next time
                try { Ctl.S.Save(); } catch { }
                tray.RefreshNow();
                Kick();
            };
            m.Items.Add(item);
        }

        ToolStripMenuItem Toggle(string text, bool on, Action flip, bool enabled = true)
        {
            var item = new ToolStripMenuItem(text) { Checked = on, Enabled = enabled };
            item.Click += (s, e) => { flip(); Ctl.S.Save(); tray.RefreshNow(); Kick(); };
            return item;
        }

        ContextMenuStrip MoreMenu()
        {
            var m = Menus.New();
            var S_ = Ctl.S;

            m.Items.Add(Toggle("Show all running apps", !S_.ShowOnlyNetworkApps, () => S_.ShowOnlyNetworkApps = !S_.ShowOnlyNetworkApps));

            var auto = new ToolStripMenuItem("Turn on automatically");
            auto.DropDownItems.Add("(loading)");
            Menus.Style(auto.DropDown);
            auto.DropDownOpening += (s, e) => tray.FillAutoMenu(auto.DropDownItems);
            m.Items.Add(auto);

            var add = new ToolStripMenuItem("Add an app...");
            add.Click += (s, e) => AddApp();
            m.Items.Add(add);

            m.Items.Add(Toggle("Show my public IP", S_.ShowPublicIp,
                () => { S_.ShowPublicIp = !S_.ShowPublicIp; tray.IpSettingChanged(); }));

            m.Items.Add(new ToolStripSeparator());
            var history = new ToolStripMenuItem("History...");
            history.Click += (s, e) => tray.OpenHistory();
            m.Items.Add(history);
            var net = Ctl.PrimaryNet;
            if (net != null)
            {
                var lim = Ctl.LimitFor(net.Key);
                var limit = new ToolStripMenuItem((lim != null ? "Data limit on " : "Set a data limit for ") + "\"" + net.Label + "\"...");
                limit.Click += (s, e) => tray.OpenLimit(net);
                m.Items.Add(limit);
                m.Items.Add(Toggle("Separate checked apps for \"" + net.Label + "\"", Ctl.HasOwnList(net.Key),
                    () => { try { Ctl.SetOwnList(!Ctl.HasOwnList(net.Key)); } catch (Exception ex) { tray.ShowError("Couldn't switch the app list.", ex); } }));
            }

            // all the on/off preferences in one place
            var settings = new ToolStripMenuItem("Settings");
            Menus.Style(settings.DropDown);
            bool startup = Startup.IsEnabled();
            var start = new ToolStripMenuItem("Start with Windows") { Checked = startup };
            start.Click += (s, e) =>
            {
                try { if (startup) Startup.Disable(); else Startup.Enable(Application.ExecutablePath); }
                catch (Exception ex) { tray.ShowError("Couldn't change the startup setting.", ex); }
            };
            settings.DropDownItems.Add(start);
            settings.DropDownItems.Add(Toggle("Keep the icon visible on the taskbar", S_.KeepIconVisible,
                () => { S_.KeepIconVisible = !S_.KeepIconVisible; TrayPromote.Apply(S_.KeepIconVisible); }, TrayPromote.Supported));
            settings.DropDownItems.Add(new ToolStripSeparator());
            settings.DropDownItems.Add(Toggle("Notify me when it turns on or off", S_.Notifications, () => S_.Notifications = !S_.Notifications));
            settings.DropDownItems.Add(Toggle("Flash the icon when a blocked app tries to connect", S_.FlashBlocked,
                () => { S_.FlashBlocked = !S_.FlashBlocked; tray.BlockWatchChanged(); }));
            settings.DropDownItems.Add(new ToolStripSeparator());
            settings.DropDownItems.Add(Toggle("Notify me when my public IP changes", S_.NotifyIpChange,
                () => S_.NotifyIpChange = !S_.NotifyIpChange, S_.ShowPublicIp));
            m.Items.Add(settings);

            m.Items.Add(new ToolStripSeparator());

            var reset = new ToolStripMenuItem("Restore normal internet access...") { Enabled = !Ctl.Busy };
            reset.Click += (s, e) => ResetAll();
            m.Items.Add(reset);

            var quit = new ToolStripMenuItem("Quit NetTrain");
            quit.Click += (s, e) => tray.Quit();
            m.Items.Add(quit);

            if (HotkeyRegistered)
            {
                m.Items.Add(new ToolStripSeparator());
                m.Items.Add(new ToolStripMenuItem("Open anytime with " + HotkeyText) { Enabled = false });
            }
            return m;
        }

        public void RowMenu(AppEntry a, Point screenPoint)
        {
            var m = Menus.New();
            m.Items.Add(new ToolStripMenuItem(a.Name) { Enabled = false });
            m.Items.Add(new ToolStripMenuItem("\u2193 " + Fmt.Bytes(a.Down) + " downloaded,  \u2191 " + Fmt.Bytes(a.Up) + " uploaded") { Enabled = false });
            if (Ctl.AlwaysBlocked.Contains(a.Path))
                m.Items.Add(new ToolStripMenuItem("Always blocked") { Enabled = false });
            m.Items.Add(new ToolStripSeparator());

            bool blocked = Ctl.AlwaysBlocked.Contains(a.Path);
            var always = new ToolStripMenuItem("Always block (even when NetTrain is off)")
            {
                Checked = blocked,
                Enabled = !a.Protected
            };
            always.Click += (s, e) =>
            {
                try { Ctl.SetAlwaysBlocked(a.Path, !blocked); }
                catch (Exception ex) { tray.ShowError("Couldn't change the firewall rule.", ex); }
                tray.RefreshNow();
                Kick();
            };
            m.Items.Add(always);

            var domains = new ToolStripMenuItem("Domains...");
            domains.Click += (s, e) => tray.OpenDomains(a.Path, a.Name);
            m.Items.Add(domains);

            var folder = new ToolStripMenuItem("Show in folder");
            folder.Click += (s, e) =>
            {
                try { Process.Start("explorer.exe", "/select,\"" + a.Path + "\""); } catch { }
            };
            m.Items.Add(folder);

            var forget = new ToolStripMenuItem("Forget this app");
            forget.Click += (s, e) =>
            {
                try
                {
                    var f = Ctl.Forget(a.Path);
                    ShowUndo("FORGOT " + f.Name.ToUpperInvariant(), () => Ctl.Undo(f));
                }
                catch (Exception ex)
                {
                    tray.ShowError("Couldn't remove the app's rules.", ex);
                }
                tray.RefreshNow();
            };
            m.Items.Add(forget);

            m.Show(screenPoint);
        }

        void AddApp()
        {
            modal = true;
            try
            {
                using (var dlg = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Add an app to NetTrain" })
                {
                    if (dlg.ShowDialog(this) == DialogResult.OK)
                    {
                        Ctl.AddApp(dlg.FileName);
                        tray.RefreshNow();
                    }
                }
            }
            finally
            {
                modal = false;
            }
            Activate();
        }

        void ResetAll()
        {
            modal = true;
            DialogResult r;
            try
            {
                r = MessageBox.Show(this,
                    "This turns NetTrain off and removes every firewall rule it created, including \"Always block\" rules. Your list of checked apps is kept.\n\nContinue?",
                    "NetTrain", MessageBoxButtons.OKCancel, MessageBoxIcon.Question);
            }
            finally
            {
                modal = false;
            }
            if (r != DialogResult.OK) return;
            try { Ctl.ResetEverything(); }
            catch (Exception ex) { tray.ShowError("Reset failed.", ex); }
            tray.RefreshNow();
            Activate();
        }
    }

    // Owner-drawn, scrollable list of apps. Each row's position, usage and checkbox state animate.
    class AppList : Control
    {
        class RowAnim
        {
            public float Y;
            public double Bytes;
            public float Check;  // 0 unchecked .. 1 checked
            public float Online; // 0 blocked .. 1 online (bar colour)
            public double DownRate, UpRate; // displayed speeds, bytes/s
            public float Pulse;  // 1 right after a blocked attempt, fades to 0
            public float Rates;  // 1 while the app is moving data (speeds shown), 0 when idle
        }

        readonly PopupForm owner;
        Theme t;
        readonly float k;
        readonly int rowH;
        readonly Font nameFont, smallFont, rateFont;
        readonly Dictionary<string, RowAnim> anims = new Dictionary<string, RowAnim>(StringComparer.OrdinalIgnoreCase);
        public List<AppEntry> Items = new List<AppEntry>();
        float checkCol = -1;    // 0 = checkbox column hidden (switch off) .. 1 = shown
        double maxShown = 1;
        float scroll;
        int scrollTarget, hover = -1;

        int S(float v) { return (int)Math.Round(v * k); }
        AppController Ctl { get { return owner.Tray.Ctl; } }

        public AppList(PopupForm owner, Theme t, float k, int rowH)
        {
            this.owner = owner;
            this.t = t;
            this.k = k;
            this.rowH = rowH;
            SetStyle(ControlStyles.UserPaint | ControlStyles.AllPaintingInWmPaint | ControlStyles.OptimizedDoubleBuffer |
                     ControlStyles.ResizeRedraw | ControlStyles.Selectable, true);
            BackColor = t.Back;
            nameFont = Fonts.Make(Fonts.GroteskMedium, 10.5f);
            smallFont = Fonts.Make(Fonts.Mono, 9f);
            rateFont = Fonts.Make(Fonts.Mono, 8.5f);
        }

        public void SetTheme(Theme next)
        {
            t = next;
            BackColor = t.Back;
            Invalidate();
        }

        // A blocked app just tried to connect: its row pulses a red dot.
        public void Pulse(string path)
        {
            RowAnim r;
            if (anims.TryGetValue(path, out r)) { r.Pulse = 1; owner.Kick(); }
        }

        // While the pointer is over the list, keep the row order fixed so a row doesn't
        // move away right as you click its checkbox.
        public void SetItems(List<AppEntry> fresh)
        {
            if (Visible && ClientRectangle.Contains(PointToClient(Cursor.Position)) && Items.Count > 0)
            {
                var byPath = fresh.ToDictionary(a => a.Path, StringComparer.OrdinalIgnoreCase);
                var ordered = new List<AppEntry>();
                foreach (var old in Items)
                {
                    AppEntry a;
                    if (byPath.TryGetValue(old.Path, out a)) { ordered.Add(a); byPath.Remove(old.Path); }
                }
                ordered.AddRange(fresh.Where(a => byPath.ContainsKey(a.Path)));
                Items = ordered;
            }
            else
            {
                Items = fresh;
            }

            for (int i = 0; i < Items.Count; i++)
            {
                var a = Items[i];
                if (!anims.ContainsKey(a.Path))
                    anims[a.Path] = new RowAnim
                    {
                        Y = i * rowH, // new rows appear in place; their bar grows from zero
                        Bytes = 0,
                        Check = Ctl.TripAllow.Contains(a.Path) ? 1 : 0,
                        Online = Ctl.IsAllowed(a) ? 1 : 0
                    };
            }
            if (checkCol < 0) checkCol = Ctl.ShownTripMode ? 1 : 0;
            ClampScroll();
            Invalidate();
        }

        // Advances every animation by dt seconds. Returns true while anything is still moving.
        public bool Step(float dt)
        {
            bool moving = false;
            checkCol = Anim.Ease(checkCol, Ctl.ShownTripMode ? 1f : 0f, dt, 12f, ref moving, 0.002f);
            double max = Items.Count == 0 ? 1 : Math.Max(1, Items.Max(a => (double)a.Bytes));
            maxShown = Anim.Ease(maxShown, max, dt, 6f, ref moving, 0.5);
            for (int i = 0; i < Items.Count; i++)
            {
                var a = Items[i];
                var r = anims[a.Path];
                r.Y = Anim.Ease(r.Y, i * rowH, dt, 14f, ref moving, 0.3f);
                r.Bytes = Anim.Ease(r.Bytes, a.Bytes, dt, 8f, ref moving, 0.5);
                r.Check = Anim.Ease(r.Check, Ctl.TripAllow.Contains(a.Path) ? 1f : 0f, dt, 18f, ref moving, 0.002f);
                r.Online = Anim.Ease(r.Online, Ctl.IsAllowed(a) ? 1f : 0f, dt, 10f, ref moving, 0.002f);
                r.Pulse = Anim.Ease(r.Pulse, 0f, dt, 2.2f, ref moving, 0.01f);
                r.Rates = Anim.Ease(r.Rates, a.DownRate + a.UpRate >= 512 ? 1f : 0f, dt, 6f, ref moving, 0.01f);
                r.DownRate = Anim.Ease(r.DownRate, a.DownRate, dt, 5f, ref moving, 8);
                r.UpRate = Anim.Ease(r.UpRate, a.UpRate, dt, 5f, ref moving, 8);
            }
            scroll = Anim.Ease(scroll, scrollTarget, dt, 18f, ref moving, 0.3f);
            if (moving) Invalidate();
            return moving;
        }

        void ClampScroll()
        {
            int max = Math.Max(0, Items.Count * rowH - Height);
            scrollTarget = Math.Max(0, Math.Min(scrollTarget, max));
            scroll = Math.Max(0, Math.Min(scroll, max));
        }

        public void ScrollBy(int delta)
        {
            scrollTarget -= delta / 120 * rowH;
            ClampScroll();
            owner.Kick();
        }

        protected override void OnMouseWheel(MouseEventArgs e)
        {
            ScrollBy(e.Delta);
        }

        protected override void OnResize(EventArgs e)
        {
            base.OnResize(e);
            ClampScroll();
        }

        int IndexAt(Point p)
        {
            int i = (p.Y + (int)Math.Round(scroll)) / rowH;
            return i >= 0 && i < Items.Count ? i : -1;
        }

        bool CheckboxesActive { get { return Ctl.S.TripMode && !Ctl.Busy; } }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            base.OnMouseMove(e);
            int i = IndexAt(e.Location);
            if (i != hover) { hover = i; Invalidate(); }
            Cursor = i >= 0 && CheckboxesActive && e.X < S(58) ? Cursors.Hand : Cursors.Default;

        }

        protected override void OnMouseLeave(EventArgs e)
        {
            base.OnMouseLeave(e);
            hover = -1;
            Invalidate();
        }

        protected override void OnMouseClick(MouseEventArgs e)
        {
            base.OnMouseClick(e);
            int i = IndexAt(e.Location);
            if (i < 0) return;
            var a = Items[i];
            if (e.Button == MouseButtons.Right)
            {
                owner.RowMenu(a, PointToScreen(e.Location));
            }
            else if (e.Button == MouseButtons.Left && CheckboxesActive && e.X < S(58))
            {
                try { Ctl.SetTripAllowed(a.Path, !Ctl.TripAllow.Contains(a.Path)); }
                catch (Exception ex) { owner.Tray.ShowError("Couldn't change the firewall rule.", ex); }
                owner.Tray.RefreshNow();
                owner.Kick();
            }
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics;
            g.Clear(t.Back);
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            if (Items.Count == 0)
            {
                const string empty = "NO TRAFFIC YET";
                int w = Theme.MeasureTracked(g, empty, smallFont, 1.5f * k);
                Size hs = Txt.MeasureText(g, "A", smallFont, Size.Empty, TextFormatFlags.NoPadding);
                Theme.DrawTracked(g, empty, smallFont, (Width - w) / 2, (Height - hs.Height) / 2, t.Muted, 1.5f * k);
                return;
            }

            for (int i = 0; i < Items.Count; i++)
            {
                var r = anims[Items[i].Path];
                int top = (int)Math.Round(r.Y - scroll);
                if (top + rowH < 0 || top > Height) continue;
                DrawRow(g, Items[i], r, top, i == hover);
            }

            int content = Items.Count * rowH;
            if (content > Height)
            {
                int thumb = Math.Max(S(28), Height * Height / content);
                int y = (int)(scroll * (Height - thumb) / (content - Height));
                Theme.FillRounded(g, t.Faint, new Rectangle(Width - S(8), y + S(2), S(3), thumb - S(4)), S(1.5f));
            }
        }

        // "↓ 1.8 MB/s   ↑ 420 KB/s", right-aligned at `right`. Arrows fade from grey to their colour
        // as the speed picks up, so idle apps stay quiet. Used by the rows and by the header total.
        public static int DrawRates(Graphics g, Control c, Theme t, Font f, double down, double up, int right, int y, float k)
        {
            return DrawRates(g, c, t, f, down, up, right, y, k, 1f);
        }

        // alpha fades the whole thing (rows hide their speeds while idle)
        public static int DrawRates(Graphics g, Control c, Theme t, Font f, double down, double up, int right, int y, float k, float alpha)
        {
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            string ds = Fmt.Rate(down), us = Fmt.Rate(up);
            int arrowW = (int)(10 * k), gap = (int)(4 * k), between = (int)(14 * k);
            int dw = Txt.MeasureText(g, ds, f, Size.Empty, np).Width;
            int uw = Txt.MeasureText(g, us, f, Size.Empty, np).Width;
            int h = Txt.MeasureText(g, "0", f, Size.Empty, np).Height;
            int total = arrowW + gap + dw + between + arrowW + gap + uw;
            if (alpha <= 0.01f) return total;
            int x = right - total;
            float downOn = (float)Math.Min(1, down / 4096.0), upOn = (float)Math.Min(1, up / 4096.0);

            DrawArrow(g, x, y, arrowW, h, true, Anim.Alpha(Anim.Mix(t.Muted, t.Accent, downOn), alpha), k);
            x += arrowW + gap;
            Txt.DrawText(g, ds, f, new Point(x, y), Anim.Alpha(Anim.Mix(t.Muted, t.Text, downOn), alpha), np);
            x += dw + between;
            DrawArrow(g, x, y, arrowW, h, false, Anim.Alpha(Anim.Mix(t.Muted, t.Text, upOn), alpha), k);
            x += arrowW + gap;
            Txt.DrawText(g, us, f, new Point(x, y), Anim.Alpha(Anim.Mix(t.Muted, t.Text, upOn), alpha), np);
            return total;
        }

        // A crisp vector arrow (the mono font's arrow glyph isn't in every build).
        static void DrawArrow(Graphics g, int x, int y, int w, int h, bool down, Color color, float k)
        {
            float cx = x + w / 2f, top = y + h * 0.18f, bottom = y + h * 0.82f, head = w * 0.42f;
            using (var pen = new Pen(color, 1.4f * k))
            {
                pen.StartCap = pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;
                g.DrawLine(pen, cx, top, cx, bottom);
                if (down) g.DrawLines(pen, new[] { new PointF(cx - head, bottom - head), new PointF(cx, bottom), new PointF(cx + head, bottom - head) });
                else g.DrawLines(pen, new[] { new PointF(cx - head, top + head), new PointF(cx, top), new PointF(cx + head, top + head) });
            }
        }

        // Usage as a row of dots; the last lit dot fades in, so the bar grows smoothly.
        void DrawDots(Graphics g, float x, float y, float width, double fraction, bool hasData, Color on, Color off)
        {
            float d = S(3), pitch = S(5.5f);
            int n = (int)((width - d) / pitch) + 1;
            if (n < 1) return;
            double lit = Math.Max(0, Math.Min(1, fraction)) * n;
            if (hasData && lit < 1) lit = 1; // anything used shows at least one dot
            using (var offB = new SolidBrush(off))
            using (var onB = new SolidBrush(on))
            {
                for (int i = 0; i < n; i++)
                {
                    var r = new RectangleF(x + i * pitch, y, d, d);
                    double f = lit - i;
                    if (f >= 1) g.FillEllipse(onB, r);
                    else if (f <= 0) g.FillEllipse(offB, r);
                    else using (var mid = new SolidBrush(Anim.Mix(off, on, (float)f))) g.FillEllipse(mid, r);
                }
            }
        }

        static void DrawFaded(Graphics g, Image img, Rectangle r, float alpha)
        {
            using (var ia = new System.Drawing.Imaging.ImageAttributes())
            {
                ia.SetColorMatrix(new System.Drawing.Imaging.ColorMatrix { Matrix33 = alpha });
                g.DrawImage(img, r, 0, 0, img.Width, img.Height, GraphicsUnit.Pixel, ia);
            }
        }

        void DrawRow(Graphics g, AppEntry a, RowAnim r, int top, bool hot)
        {
            const int Pad = 24;
            const TextFormatFlags np = TextFormatFlags.NoPadding;
            bool always = Ctl.AlwaysBlocked.Contains(a.Path);
            float cc = Math.Max(0, checkCol);
            int right = Width - S(Pad);

            if (hot) Theme.FillRounded(g, t.Hover, new Rectangle(S(10), top + S(2), Width - S(22), rowH - S(4)), S(14));

            // round checkbox (slides/fades out when the switch is off)
            if (cc > 0.01f)
            {
                float d = S(20);
                var box = new RectangleF(S(Pad) - S(14) * (1 - cc), top + (rowH - d) / 2f, d, d);
                using (var pen = new Pen(Anim.Alpha(t.CheckBorder, cc * (1 - r.Check)), 1.4f * k))
                    g.DrawEllipse(pen, box.X + 0.7f, box.Y + 0.7f, box.Width - 1.4f, box.Height - 1.4f);
                if (r.Check > 0.01f)
                {
                    using (var b = new SolidBrush(Anim.Alpha(t.Text, cc * r.Check))) g.FillEllipse(b, box);
                    using (var pen = new Pen(Anim.Alpha(t.Back, cc * r.Check), 1.8f * k))
                    {
                        pen.StartCap = pen.EndCap = LineCap.Round;
                        pen.LineJoin = LineJoin.Round;
                        g.DrawLines(pen, new[]
                        {
                            new PointF(box.X + 5.5f * k, box.Y + 10.3f * k),
                            new PointF(box.X + 8.6f * k, box.Y + 13.3f * k),
                            new PointF(box.X + 14.5f * k, box.Y + 7f * k)
                        });
                    }
                }
            }

            // greyscale icon, dimmed when the app is blocked
            float shift = S(34) * cc;
            var icon = new RectangleF(S(Pad) + shift, top + (rowH - S(28)) / 2f, S(28), S(28));
            // allowed apps keep their own colour icon; blocked ones fade to a dimmed greyscale
            var iconRect = Rectangle.Round(icon);
            if (r.Online < 0.99f) DrawFaded(g, Icons.Gray(a.Path), iconRect, (1 - r.Online) * 0.45f);
            if (r.Online > 0.01f) DrawFaded(g, Icons.For(a.Path), iconRect, r.Online);

            if (r.Pulse > 0.01f)
            {
                float pd = S(8);
                using (var b = new SolidBrush(Anim.Alpha(t.Accent, r.Pulse)))
                    g.FillEllipse(b, icon.Right - pd * 0.6f, icon.Y - pd * 0.4f, pd, pd);
                using (var pen = new Pen(Anim.Alpha(t.Accent, r.Pulse * 0.5f), 1.4f * k))
                {
                    float grow = S(6) * (1 - r.Pulse);
                    g.DrawEllipse(pen, icon.Right - pd * 0.6f - grow, icon.Y - pd * 0.4f - grow, pd + grow * 2, pd + grow * 2);
                }
            }

            int x = (int)Math.Round(icon.Right + S(14));

            // line 1: name, then speeds (or BLOCKED) on the right
            int line1 = top + S(12);
            int rightBlock;
            if (always)
            {
                const string blocked = "BLOCKED";
                rightBlock = Theme.MeasureTracked(g, blocked, rateFont, 1.5f * k);
                Theme.DrawTracked(g, blocked, rateFont, right - rightBlock, line1 + S(3), t.Danger, 1.5f * k);
            }
            else
            {
                // the name gets the space back while the app is idle
                rightBlock = (int)(DrawRates(g, this, t, rateFont, r.DownRate, r.UpRate, right, line1 + S(2), k, r.Rates) * r.Rates);
            }
            Color nameColor = a.Running || a.Bytes > 0 ? t.Text : t.Muted;
            int nameW = Math.Max(S(40), right - rightBlock - S(12) - x);
            Txt.DrawText(g, a.Name, nameFont, new Rectangle(x, line1, nameW, S(22)), nameColor,
                TextFormatFlags.EndEllipsis | np | TextFormatFlags.SingleLine);

            // line 2: dotted usage bar, amount right-aligned in a fixed-width column
            int line2 = top + S(38);
            string amount = Fmt.Bytes((long)Math.Round(r.Bytes)).ToUpperInvariant();
            int amountCol = Txt.MeasureText(g, "000.0 MB", smallFont, Size.Empty, np).Width;
            int aw = Txt.MeasureText(g, amount, smallFont, Size.Empty, np).Width;
            int ah = Txt.MeasureText(g, "0", smallFont, Size.Empty, np).Height;
            Txt.DrawText(g, amount, smallFont, new Point(right - aw, line2), Anim.Mix(t.Muted, t.Text, r.Online), np);
            float barW = right - amountCol - S(14) - x;
            DrawDots(g, x, line2 + (ah - S(3)) / 2f, barW, r.Bytes / Math.Max(1, maxShown), r.Bytes > 0,
                Anim.Mix(t.Muted, t.Text, r.Online), t.Faint);
        }
    }
}
