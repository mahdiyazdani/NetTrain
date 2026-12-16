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
            popup.RefreshView();
            Settle(popup, list, 1f);
            var on = Snap(popup);

            popup.ApplyTheme(Theme.MakeLight()); // not visible, so it applies straight away
            Settle(popup, list, 1f);
            var light = Snap(popup);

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
