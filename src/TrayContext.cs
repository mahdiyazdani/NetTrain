// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Drawing;
using System.Linq;
using System.Threading;
using System.Windows.Forms;
using Microsoft.Win32;
using System.Net.NetworkInformation;

namespace NetTrain
{
    class TrayContext : ApplicationContext
    {
        public readonly AppController Ctl = new AppController();
        public string Warning;

        // public IP
        public PublicIp.Info Ip;
        public bool IpLooking, IpOffline;
        System.Windows.Forms.Timer ipTimer, ipSoon, netSoon;
        int netChecks;
        string lastView;
        ToolStripMenuItem copyIpItem;

        readonly NotifyIcon tray;
        readonly PopupForm popup;
        Icon iconOn, iconOff;
        readonly ToolStripMenuItem toggleItem;
        readonly System.Windows.Forms.Timer refreshTimer, netTimer, saveTimer, pinTimer;
        bool quitting;

        public TrayContext(bool startHidden, EventWaitHandle showSignal, EventWaitHandle quitSignal)
        {
            try
            {
                Ctl.Init();
            }
            catch (Exception e)
            {
                MessageBox.Show("NetTrain couldn't talk to Windows Firewall, so blocking won't work.\n\n" + e.Message,
                    "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
            Traffic.Start(); // data usage; the app still works if this fails
            Ctl.BlockedAttempt += path =>
            {
                FlashTray();
                if (popup.Visible) popup.RefreshView(); // move it to the top (animated)
                popup.PulseRow(path);
            };

            MakeTrayIcons();
            SystemEvents.UserPreferenceChanged += OnThemeChanged;
            // Restart/shutdown/sign-out doesn't send the normal quit, so save usage as Windows ends the session.
            SystemEvents.SessionEnding += OnSessionEnding;

            Menus.Init(Theme.Detect());
            var menu = Menus.New();
            var open = new ToolStripMenuItem("Open NetTrain") { Font = new Font(SystemFonts.MenuFont, FontStyle.Bold) };
            open.Click += (s, e) => ShowPopup(false);
            toggleItem = new ToolStripMenuItem("Turn on");
            toggleItem.Click += (s, e) => ToggleTrip();
            var quit = new ToolStripMenuItem("Quit");
            quit.Click += (s, e) => Quit();
            copyIpItem = new ToolStripMenuItem("Copy IP address");
            copyIpItem.Click += (s, e) => CopyIp();
            menu.Items.AddRange(new ToolStripItem[] { open, toggleItem, copyIpItem, new ToolStripSeparator(), quit });
            menu.Opening += (s, e) =>
            {
                copyIpItem.Visible = Ctl.S.ShowPublicIp;
                copyIpItem.Enabled = Ip != null;
                copyIpItem.Text = Ip != null ? "Copy IP address  " + Ip.Ip : "Copy IP address";
            };

            tray = new NotifyIcon { Icon = iconOff, Text = "NetTrain", ContextMenuStrip = menu, Visible = true };
            tray.MouseClick += (s, e) => { if (e.Button == MouseButtons.Left) TogglePopup(); };

            popup = new PopupForm(this);
            popup.Icon = Icons.Make(Color.White, 32, Color.FromArgb(10, 10, 10));
            IntPtr force = popup.Handle; // create the window now so other threads can BeginInvoke on it

            ThreadPool.RegisterWaitForSingleObject(showSignal,
                (state, timedOut) => { try { popup.BeginInvoke((MethodInvoker)(() => ShowPopup(false))); } catch { } },
                null, -1, false);
            // Sent by the installer before it replaces the exe: quit quietly, keep everything as it is.
            ThreadPool.RegisterWaitForSingleObject(quitSignal,
                (state, timedOut) => { try { popup.BeginInvoke((MethodInvoker)QuitQuietly); } catch { } },
                null, -1, true);

            refreshTimer = new System.Windows.Forms.Timer { Interval = 2000 };
            refreshTimer.Tick += (s, e) =>
            {
                RefreshNow();
                refreshTimer.Interval = popup.Visible ? 1000 : 2000; // livelier while you're looking
            };
            netTimer = new System.Windows.Forms.Timer { Interval = 10000 };
            netTimer.Tick += (s, e) => CheckNetworks();
            saveTimer = new System.Windows.Forms.Timer { Interval = 30000 };
            saveTimer.Tick += (s, e) => Ctl.Usage.Save();

            // Windows creates the icon's settings entry a moment after the icon first appears, so retry for a minute.
            int pinTries = 0;
            pinTimer = new System.Windows.Forms.Timer { Interval = 3000 };
            pinTimer.Tick += (s, e) =>
            {
                pinTries++;
                if (TrayPromote.Apply(Ctl.S.KeepIconVisible) > 0 || pinTries >= 20) pinTimer.Stop();
            };

            Application.ApplicationExit += (s, e) => Ctl.Shutdown();

            RefreshNow();
            CheckNetworks();
            refreshTimer.Start();
            netTimer.Start();
            saveTimer.Start();
            if (TrayPromote.Supported) pinTimer.Start();

            // Public IP: look it up now, when the network changes (debounced), and every 5 minutes.
            ipSoon = new System.Windows.Forms.Timer { Interval = 3000 };
            ipSoon.Tick += (s, e) => { ipSoon.Stop(); LookupIp(); };
            // React to Wi-Fi switches right away (the 10 s check is just a backup). Windows reports the change
            // before the new network has a name, so wait a moment, then check again a bit later.
            netSoon = new System.Windows.Forms.Timer { Interval = 1500 };
            netSoon.Tick += (s, e) =>
            {
                CheckNetworks();
                if (++netChecks >= 3) { netSoon.Stop(); netChecks = 0; }
            };
            ipTimer = new System.Windows.Forms.Timer { Interval = 5 * 60 * 1000 };
            ipTimer.Tick += (s, e) => LookupIp();
            ipTimer.Start();
            NetworkChange.NetworkAddressChanged += OnAddressChanged;
            LookupIp();
            Ctl.UpdateBlockWatch();

            if (!startHidden) ShowPopup(false);
        }

#if PREVIEW
        // Used only by the layout preview build; never compiled into the real app.
        public TrayContext(PopupForm unused)
        {
            Ctl.S = new Settings();
        }
        public PopupForm MakePreviewPopup() { return new PopupForm(this); }
#endif

        void OnAddressChanged(object sender, EventArgs e)
        {
            try
            {
                popup.BeginInvoke((MethodInvoker)(() =>
                {
                    ipSoon.Stop(); ipSoon.Start();
                    netSoon.Stop(); netChecks = 0; netSoon.Start();
                }));
            }
            catch
            {
            }
        }

        public void LookupIp()
        {
            if (!Ctl.S.ShowPublicIp || IpLooking) return;
            IpLooking = true;
            popup.Invalidate();
            var ui = SynchronizationContext.Current;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                PublicIp.Info result = null;
                try { result = PublicIp.Lookup(); } catch { }
                ui.Post(__ => IpResult(result), null);
            });
        }

        void IpResult(PublicIp.Info result)
        {
            IpLooking = false;
            if (!Ctl.S.ShowPublicIp) return;
            IpOffline = result == null;
            if (result != null)
            {
                var old = Ip;
                Ip = result;
                if (Ctl.S.NotifyIpChange && PublicIp.IsBigChange(old, result)) // small shuffles just update quietly
                    Notify("New IP address", Describe(result) + "\nWas " + Describe(old));
            }
            UpdateTray();
            popup.Invalidate();
            popup.Kick();
        }

        static string Describe(PublicIp.Info i)
        {
            return i.Ip + (i.CountryName != null ? " \u00b7 " + i.CountryName : "");
        }

        public void IpSettingChanged()
        {
            if (Ctl.S.ShowPublicIp) LookupIp();
            else { Ip = null; IpOffline = false; }
            UpdateTray();
            popup.RefreshView();
        }

        public void CopyIp()
        {
            if (Ip == null) return;
            try
            {
                Clipboard.SetText(Ip.Ip);
                popup.ShowCopied();
            }
            catch
            {
            }
        }

        // Tray icon flash for a blocked attempt: red -> white -> red, twice, ~0.8 s.
        System.Windows.Forms.Timer flashTimer;
        Icon[] flashFrames;
        int flashStep = -1;

        Icon[] flashing; // the frames of the flash in progress (a theme change can't swap them mid-flash)

        void FlashTray()
        {
            if (flashStep >= 0 || !Ctl.S.TripMode) return; // one flash at a time
            if (flashFrames == null)
            {
                int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
                var frames = new Icon[5];
                for (int i = 0; i < 5; i++)
                    frames[i] = Icons.Make(Anim.Mix(TrayGlyph, Icons.On, i / 4f), size, Color.Empty); // normal -> red
                flashFrames = frames;
            }
            flashing = flashFrames;
            if (flashTimer == null)
            {
                flashTimer = new System.Windows.Forms.Timer { Interval = 40 };
                flashTimer.Tick += (s, e) =>
                {
                    // two red pulses: quick fade in, hold, fade out, short gap, again
                    int[] seq = { 2, 4, 4, 4, 4, 4, 3, 2, 1, 0, 0, 0, 2, 4, 4, 4, 4, 4, 3, 2, 1, 0 };
                    var frames = flashing;
                    if (frames == null || flashStep < 0 || flashStep >= seq.Length || quitting)
                    {
                        flashTimer.Stop();
                        flashStep = -1;
                        if (!quitting) UpdateTray();
                        return;
                    }
                    try { tray.Icon = frames[seq[flashStep++]]; }
                    catch { flashTimer.Stop(); flashStep = -1; }
                };
            }
            flashStep = 0;
            flashTimer.Start();
        }

        // TripMode-style tray icon: a monochrome train in the taskbar's colour. Full strength when on,
        // dimmed when off, and it flashes red when a blocked app tries to connect.
        Color TrayGlyph { get { return Icons.TaskbarIsLight() ? Color.FromArgb(28, 28, 28) : Color.White; } }

        void OnSessionEnding(object sender, SessionEndingEventArgs e)
        {
            try { Ctl.Usage.Save(); } catch { }
        }

        void MakeTrayIcons()
        {
            int size = Math.Max(16, SystemInformation.SmallIconSize.Width);
            iconOn = Icons.Make(TrayGlyph, size, Color.Empty);
            iconOff = Icons.Make(Color.FromArgb(110, TrayGlyph), size, Color.Empty);
        }

        void OnThemeChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (e.Category != UserPreferenceCategory.General) return;
            try
            {
                popup.BeginInvoke((MethodInvoker)(() =>
                {
                    var next = Theme.Detect();
                    Menus.Init(next);
                    popup.ApplyTheme(next);
                    MakeTrayIcons();
                    flashFrames = null;
                    UpdateTray();
                }));
            }
            catch
            {
            }
        }

        // ---------- windows ----------

        HistoryForm history;
        LimitForm limitForm;
        readonly Dictionary<string, DomainsForm> domains = new Dictionary<string, DomainsForm>(StringComparer.OrdinalIgnoreCase);

        public void OpenHistory()
        {
            if (history == null || history.IsDisposed)
            {
                history = new HistoryForm(Ctl);
                history.Show();
            }
            history.Activate();
        }

        public void OpenLimit(Networks.Info net)
        {
            if (limitForm != null && !limitForm.IsDisposed) limitForm.Close();
            limitForm = new LimitForm(Ctl, net);
            limitForm.FormClosed += (s, e) => { RefreshNow(); popup.Kick(); };
            limitForm.Show();
            limitForm.Activate();
        }

        public void OpenDomains(string path, string name)
        {
            DomainsForm f;
            if (!domains.TryGetValue(path, out f) || f.IsDisposed)
            {
                f = new DomainsForm(Ctl, path, name);
                domains[path] = f;
                f.Show();
            }
            f.Activate();
        }

        public void BlockWatchChanged()
        {
            Ctl.UpdateBlockWatch();
        }

        // Every notification goes through here. None while the flyout is open: you're already looking at it,
        // and the notification would cover the flyout.
        void Balloon(string title, string text, ToolTipIcon icon)
        {
            if (popup.Visible) return;
            try { tray.ShowBalloonTip(4000, title, text, icon); } catch { }
        }

        public void Notify(string title, string text)
        {
            if (Ctl.S == null || !Ctl.S.Notifications) return;
            Balloon(title, text, ToolTipIcon.None);
        }

        string AllowedSummary()
        {
            var names = Ctl.TripAllow
                .Select(p => { AppEntry a; return Ctl.Apps.TryGetValue(p, out a) ? a.Name : System.IO.Path.GetFileNameWithoutExtension(p); })
                .OrderBy(n => n, StringComparer.CurrentCultureIgnoreCase)
                .ToList();
            if (names.Count == 0) return "Nothing is checked, so every app is blocked.";
            string list = names.Count <= 3 ? string.Join(", ", names.ToArray())
                : string.Join(", ", names.Take(2).ToArray()) + " and " + (names.Count - 2) + " more";
            return "Only checked apps can use the internet: " + list + ".";
        }

        void NotifyState()
        {
            if (Ctl.S.TripMode) Notify("NetTrain is on", AllowedSummary());
            else Notify("NetTrain is off", "Every app can use the internet again.");
        }

        public void RefreshNow()
        {
            try { Ctl.Refresh(); } catch { }
            try
            {
                Ctl.CheckLimits((title, text) => Notify(title, text), error =>
                {
                    if (error == null) Ctl.UpdateBlockWatch();
                    UpdateTray();
                    popup.Kick();
                });
            }
            catch
            {
            }
            if (popup.Visible) popup.RefreshView();
            UpdateTray();
        }

        void CheckNetworks()
        {
            try
            {
                Ctl.CheckNetworks((msg, error) =>
                {
                    if (error != null) Balloon("NetTrain", "Couldn't switch automatically: " + error.Message, ToolTipIcon.Warning);
                    else Notify(Ctl.S.TripMode ? "NetTrain is on" : "NetTrain is off", msg);
                    Ctl.UpdateBlockWatch();
                    RefreshNow();
                    popup.Kick();
                });
            }
            catch (Exception e)
            {
                Balloon("NetTrain", "Couldn't switch automatically: " + e.Message, ToolTipIcon.Warning);
            }
            Warning = Firewall.Warning();
            string viewNow = Ctl.ViewNetwork;
            if (viewNow != lastView) { lastView = viewNow; RefreshNow(); popup.Kick(); } // switched Wi-Fi: show that network's numbers
            if (Ctl.Busy) { UpdateTray(); popup.Kick(); }
            if (popup.Visible) popup.Invalidate();
        }

        void UpdateTray()
        {
            bool on = Ctl.S != null && Ctl.ShownTripMode;
            if (flashStep < 0) tray.Icon = on ? iconOn : iconOff;
            string state = on ? "NetTrain is on" : "NetTrain is off";
            string tip = Ip != null ? state + "  \u00b7  " + (Ip.Country != null ? Ip.Country + " " : "") + Ip.Ip : state;
            tray.Text = tip.Length > 63 ? tip.Substring(0, 63) : tip; // Windows limit
            toggleItem.Text = on ? "Turn off" : "Turn on";
        }

        // The switch flips and animates straight away; the firewall work runs in the background.
        // It stays locked until that's done and for at least MinSwitchMs, so rapid clicks can't pile up.
        const int MinSwitchMs = 1500;
        DateTime cooldownUntil = DateTime.MinValue;
        public bool SwitchLocked { get { return Ctl.Busy || DateTime.Now < cooldownUntil; } }

        public void ToggleTrip()
        {
            if (SwitchLocked) return;
            bool target = !Ctl.S.TripMode;
            cooldownUntil = DateTime.Now.AddMilliseconds(MinSwitchMs);
            bool started = Ctl.SetTripModeByHand(target, error =>
            {
                if (error != null) ShowError("Couldn't switch NetTrain " + (target ? "on." : "off."), error);
                else NotifyState();
                Ctl.UpdateBlockWatch();
                RefreshNow();
                popup.Kick();
                // repaint once more when the cooldown ends, so the switch shows as clickable again
                var t = new System.Windows.Forms.Timer { Interval = Math.Max(1, (int)(cooldownUntil - DateTime.Now).TotalMilliseconds + 20) };
                t.Tick += (s, e) => { t.Stop(); t.Dispose(); popup.Kick(); popup.Invalidate(); };
                t.Start();
            });
            if (!started) return;
            UpdateTray();
            popup.Invalidate();
            popup.Kick();
        }

        public void TogglePopupFromHotkey()
        {
            if (popup.Visible) popup.HideNow();
            else ShowPopup(false);
        }

        void TogglePopup()
        {
            if (popup.Visible) popup.HideNow();
            else if ((DateTime.Now - popup.HiddenAt).TotalMilliseconds > 350) ShowPopup(true); // click that just closed it
        }

        void ShowPopup(bool atCursor)
        {
            RefreshNow();
            popup.ShowNear(atCursor);
        }

        public void FillAutoMenu(ToolStripItemCollection items)
        {
            items.Clear();
            var cmp = StringComparer.OrdinalIgnoreCase;
            var current = Ctl.CurrentNets.Where(n => !n.IsTether).ToList();

            if (current.Count == 0) items.Add(new ToolStripMenuItem("Not connected to a network") { Enabled = false });
            foreach (var n in current)
            {
                string key = n.Key;
                var item = new ToolStripMenuItem("On \"" + n.Label + "\" (connected now)") { Checked = Ctl.S.TripNetworks.Contains(key, cmp) };
                item.Click += (s, e) => { Ctl.ToggleTripNetwork(key); CheckNetworks(); popup.Invalidate(); };
                items.Add(item);
            }

            var tether = new ToolStripMenuItem("When tethering to a phone over USB") { Checked = Ctl.S.AutoTether };
            tether.Click += (s, e) => { Ctl.ToggleAutoTether(); CheckNetworks(); };
            items.Add(new ToolStripSeparator());
            items.Add(tether);

            var others = Ctl.S.TripNetworks.Where(key => !current.Any(n => cmp.Equals(n.Key, key))).ToList();
            if (others.Count > 0)
            {
                items.Add(new ToolStripSeparator());
                items.Add(new ToolStripMenuItem("Other remembered networks (click to forget)") { Enabled = false });
                foreach (string key in others)
                {
                    string k = key;
                    string label = k.StartsWith("net:") ? k.Substring(4) : k;
                    var item = new ToolStripMenuItem("On \"" + label + "\"") { Checked = true };
                    item.Click += (s, e) => { Ctl.ToggleTripNetwork(k); CheckNetworks(); };
                    items.Add(item);
                }
            }
        }

        public void ShowError(string what, Exception e)
        {
            MessageBox.Show(what + "\n\n" + e.Message, "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Warning);
        }

        public void Quit()
        {
            if (quitting) return;
            if (Ctl.Busy)
            {
                MessageBox.Show("NetTrain is still switching. Try again in a moment.", "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return;
            }
            if (Ctl.S.TripMode)
            {
                var r = MessageBox.Show(
                    "NetTrain is on. Turn it off before quitting?\n\n" +
                    "If you leave it on, unchecked apps stay blocked until you open NetTrain again and turn it off.",
                    "NetTrain", MessageBoxButtons.YesNoCancel, MessageBoxIcon.Question);
                if (r == DialogResult.Cancel) return;
                if (r == DialogResult.Yes)
                {
                    try { Ctl.SetTripMode(false, false); }
                    catch (Exception e) { ShowError("Couldn't turn NetTrain off.", e); }
                }
            }
            Shutdown();
        }

        void QuitQuietly()
        {
            if (quitting) return;
            Shutdown();
        }

        void Shutdown()
        {
            quitting = true;
            SystemEvents.UserPreferenceChanged -= OnThemeChanged;
            SystemEvents.SessionEnding -= OnSessionEnding;
            NetworkChange.NetworkAddressChanged -= OnAddressChanged;
            if (ipTimer != null) ipTimer.Stop();
            pinTimer.Stop();
            refreshTimer.Stop();
            netTimer.Stop();
            saveTimer.Stop();
            Ctl.Shutdown();
            tray.Visible = false;
            tray.Dispose();
            ExitThread();
        }
    }
}
