// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Drawing;
using System.Reflection;
using System.Windows.Forms;

namespace NetTrain
{
    // Layout preview only (Linux/Mono). Renders the flyout off, mid-animation and on.
    static class PreviewMain
    {
        static void Add(AppController c, string path, string name, long bytes, bool allow, bool running = true, bool blocked = false, double down = 0, double up = 0)
        {
            c.Apps[path] = new AppEntry { Path = path, Name = name, Bytes = bytes, Down = bytes * 9 / 10, Up = bytes / 10,
                                          Running = running, HasNet = running, DownRate = down, UpRate = up };
            if (allow) c.TripAllow.Add(path);
            if (blocked) c.AlwaysBlocked.Add(path);
        }

        static Bitmap Snap(PopupForm popup)
        {
            var bmp = new Bitmap(popup.Width, popup.Height);
            popup.DrawToBitmap(bmp, new Rectangle(0, 0, popup.Width, popup.Height));
            var list = popup.Controls[0];
            using (var lb = new Bitmap(list.Width, list.Height))
            {
                list.DrawToBitmap(lb, new Rectangle(0, 0, list.Width, list.Height));
                using (var g = Graphics.FromImage(bmp)) g.DrawImage(lb, list.Left, list.Top);
            }
            return bmp;
        }

        static void Settle(PopupForm popup, AppList list, float knob)
        {
            for (int i = 0; i < 200; i++) list.Step(0.03f);
            typeof(PopupForm).GetField("knob", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(popup, knob);
            typeof(PopupForm).GetField("totalShown", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(popup, 131000000.0);
        }

        [STAThread]
        static void Main(string[] args)
        {
            var tray = new TrayContext((PopupForm)null);
            var c = tray.Ctl;
            Add(c, @"C:\Zoom\Zoom.exe", "Zoom Workplace", 58616627, true, true, false, 1.8 * 1024 * 1024, 420 * 1024);
            Add(c, @"C:\Edge\msedge.exe", "Microsoft Edge", 39740211, true, true, false, 32.2 * 1024 * 1024, 3 * 1024);
            Add(c, @"C:\Slack\slack.exe", "Slack", 36071014, true);
            Add(c, @"C:\Windows\System32\svchost.exe", "Windows services", 3040870, false);
            Add(c, @"C:\OneDrive\OneDrive.exe", "Microsoft OneDrive", 205824, false);
            Add(c, @"C:\Steam\steam.exe", "Steam", 129024, false, true, true);
            Add(c, @"C:\Dropbox\Dropbox.exe", "Dropbox", 11264, false);

            tray.Ip = new PublicIp.Info { Ip = "203.0.113.42", Country = "DE", CountryName = "Germany" };
            c.PrimaryNet = new Networks.Info { Key = "net:My Hotspot", Label = "My Hotspot" };
            var popup = tray.MakePreviewPopup();
            popup.CreateControl();
            var list = (AppList)popup.Controls[0];

            c.S.TripMode = false;
            popup.RefreshView();
            Settle(popup, list, 0f);
            var off = Snap(popup);

            c.S.TripMode = true;
            for (int i = 0; i < 4; i++) list.Step(0.016f);
            typeof(PopupForm).GetField("knob", BindingFlags.NonPublic | BindingFlags.Instance).SetValue(popup, 0.6f);
            var mid = Snap(popup);

            c.Period = Period.Live;
            c.LastBlocked[@"C:\Dropbox\Dropbox.exe"] = DateTime.Now; // just tried to connect
            popup.RefreshView();
            ((AppList)popup.Controls[0]).Pulse(@"C:\Dropbox\Dropbox.exe");
            Settle(popup, list, 1f);
            var on = Snap(popup);

            popup.ApplyTheme(Theme.MakeLight()); // not visible, so it applies straight away
            Settle(popup, list, 1f);
            var light = Snap(popup);

            // the new windows, with sample data
            var rnd = new Random(7);
            for (int i = 0; i < 30; i++)
            {
                string date = DateTime.Today.AddDays(-i).ToString("yyyy-MM-dd");
                long scale = i % 7 == 2 ? 6 : 1 + rnd.Next(4);
                c.Usage.AddOn(date, "net:My Hotspot", "My Hotspot", @"C:\Edge\msedge.exe", scale * 80L * 1024 * 1024, scale * 4L * 1024 * 1024);
                c.Usage.AddOn(date, "net:My Hotspot", "My Hotspot", @"C:\Slack\slack.exe", scale * 20L * 1024 * 1024, 2L * 1024 * 1024);
                c.Usage.AddOn(date, "net:Home", "Home", @"C:\Steam\steam.exe", rnd.Next(900) * 1024L * 1024, 0);
            }
            c.SetLimit("net:My Hotspot", 10L * 1024 * 1024 * 1024, false);
            var hist = new HistoryForm(c);
            hist.CreateControl();
            var lim = new LimitForm(c, c.PrimaryNet);
            lim.CreateControl();
            Traffic.PreviewName(System.Net.IPAddress.Parse("13.107.21.200"), "www.bing.com");
            Traffic.PreviewName(System.Net.IPAddress.Parse("13.107.42.14"), "edge.microsoft.com");
            Traffic.PreviewName(System.Net.IPAddress.Parse("142.250.74.78"), "www.google.com");
            c.PreviewDomain(@"C:\Edge\msedge.exe", System.Net.IPAddress.Parse("13.107.21.200"), 18L * 1024 * 1024);
            c.PreviewDomain(@"C:\Edge\msedge.exe", System.Net.IPAddress.Parse("13.107.42.14"), 6L * 1024 * 1024);
            c.PreviewDomain(@"C:\Edge\msedge.exe", System.Net.IPAddress.Parse("142.250.74.78"), 2L * 1024 * 1024);
            c.PreviewDomain(@"C:\Edge\msedge.exe", System.Net.IPAddress.Parse("151.101.1.140"), 900L * 1024);
            var dom = new DomainsForm(c, @"C:\Edge\msedge.exe", "Microsoft Edge");
            dom.CreateControl();
            Func<Form, Bitmap> snapForm = f =>
            {
                var b = new Bitmap(f.ClientSize.Width, f.ClientSize.Height);
                f.DrawToBitmap(b, new Rectangle(0, 0, b.Width, b.Height));
                foreach (Control child in f.Controls)
                {
                    using (var cb = new Bitmap(Math.Max(1, child.Width), Math.Max(1, child.Height)))
                    {
                        child.DrawToBitmap(cb, new Rectangle(0, 0, cb.Width, cb.Height));
                        using (var g = Graphics.FromImage(b)) g.DrawImage(cb, child.Left, child.Top);
                    }
                }
                return b;
            };
            using (var w = new Bitmap(hist.ClientSize.Width + lim.ClientSize.Width + dom.ClientSize.Width + 40,
                                      Math.Max(hist.ClientSize.Height, Math.Max(lim.ClientSize.Height, dom.ClientSize.Height))))
            {
                using (var g = Graphics.FromImage(w))
                {
                    g.Clear(Color.FromArgb(225, 225, 232));
                    g.DrawImage(snapForm(hist), 0, 0);
                    g.DrawImage(snapForm(lim), hist.ClientSize.Width + 20, 0);
                    g.DrawImage(snapForm(dom), hist.ClientSize.Width + lim.ClientSize.Width + 40, 0);
                }
                w.Save("windows-preview.png");
            }

            popup.RefreshView();
            Settle(popup, list, 1f);
            var withLimit = Snap(popup);
            withLimit.Save("limit-header-preview.png");

            using (var strip = new Bitmap(off.Width * 4 + 60, off.Height))
            {
                using (var g = Graphics.FromImage(strip))
                {
                    g.Clear(Color.FromArgb(225, 225, 232));
                    g.DrawImage(off, 0, 0);
                    g.DrawImage(mid, off.Width + 20, 0);
                    g.DrawImage(on, off.Width * 2 + 40, 0);
                    g.DrawImage(light, off.Width * 3 + 60, 0);
                }
                strip.Save(args.Length > 0 ? args[0] : "preview.png");
            }
        }
    }
}
