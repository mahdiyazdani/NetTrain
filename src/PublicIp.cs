// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Globalization;
using System.IO;
using System.Net;
using System.Drawing;
using System.Text.RegularExpressions;

namespace NetTrain
{
    // Looks up this PC's public IP and its country. These are the only requests NetTrain itself makes:
    //   1. https://api4.ipify.org (IPv4), or https://api64.ipify.org if there's no IPv4
    //   2. https://api.country.is/<ip> for the country, or https://ipinfo.io/<ip>/country as a fallback
    // About 1 KB each time. Turn it off in the ... menu.
    static class PublicIp
    {
        public class Info
        {
            public string Ip;
            public string Country;     // ISO code, e.g. "DE"; null if unknown
            public string CountryName; // e.g. "Germany"
        }

        static string Get(string url)
        {
            var req = (HttpWebRequest)WebRequest.Create(url);
            req.Timeout = 6000;
            req.ReadWriteTimeout = 6000;
            req.UserAgent = "NetTrain";
            using (var resp = req.GetResponse())
            using (var r = new StreamReader(resp.GetResponseStream()))
                return r.ReadToEnd().Trim();
        }

        // Worth a notification? Only when you've really moved: a different country, or a different network
        // (first two parts of an IPv4 address, first 32 bits of an IPv6 one). ISPs shuffle addresses
        // inside their own block (94.156.65.86 -> 94.156.65.71), and that isn't news.
        public static bool IsBigChange(Info before, Info after)
        {
            if (before == null || after == null || before.Ip == after.Ip) return false;
            if (before.Country != null && after.Country != null &&
                !string.Equals(before.Country, after.Country, StringComparison.OrdinalIgnoreCase)) return true;

            IPAddress a, b;
            if (!IPAddress.TryParse(before.Ip, out a) || !IPAddress.TryParse(after.Ip, out b)) return true;
            if (a.AddressFamily != b.AddressFamily) return false; // same connection, IPv4 <-> IPv6
            byte[] x = a.GetAddressBytes(), y = b.GetAddressBytes();
            int prefix = x.Length == 4 ? 2 : 4;
            for (int i = 0; i < prefix; i++)
                if (x[i] != y[i]) return true;
            return false;
        }

        // Blocking; call it off the UI thread. Returns null when there's no internet.
        public static Info Lookup()
        {
            string ip = null;
            foreach (string url in new[] { "https://api4.ipify.org", "https://api64.ipify.org" })
            {
                try
                {
                    string s = Get(url);
                    IPAddress parsed;
                    if (IPAddress.TryParse(s, out parsed)) { ip = s; break; }
                }
                catch
                {
                }
            }
            if (ip == null) return null;

            string cc = null;
            try
            {
                var m = Regex.Match(Get("https://api.country.is/" + ip), "\"country\"\\s*:\\s*\"([A-Za-z]{2})\"");
                if (m.Success) cc = m.Groups[1].Value;
            }
            catch
            {
            }
            if (cc == null)
            {
                try
                {
                    string s = Get("https://ipinfo.io/" + ip + "/country");
                    if (Regex.IsMatch(s, "^[A-Za-z]{2}$")) cc = s;
                }
                catch
                {
                }
            }

            var info = new Info { Ip = ip };
            if (cc != null)
            {
                info.Country = cc.ToUpperInvariant();
                try { info.CountryName = new RegionInfo(info.Country).EnglishName; }
                catch { info.CountryName = info.Country; }
            }
            return info;
        }
    }

    // Country flags from flag-icons (MIT), pre-rendered into assets/flags.png.
    static class Flags
    {
        const int W = 48, H = 36, Cols = 20;
        static Bitmap sheet;
        static string[] codes;
        static readonly System.Collections.Generic.Dictionary<string, Image> cache =
            new System.Collections.Generic.Dictionary<string, Image>(StringComparer.OrdinalIgnoreCase);

        public static Image For(string country)
        {
            if (string.IsNullOrEmpty(country)) return null;
            Image img;
            if (cache.TryGetValue(country, out img)) return img;
            try
            {
                var asm = typeof(Flags).Assembly;
                if (sheet == null)
                {
                    using (var s = asm.GetManifestResourceStream("NetTrain.Assets.flags.png"))
                        sheet = new Bitmap(s);
                    using (var s = asm.GetManifestResourceStream("NetTrain.Assets.flags.txt"))
                    using (var r = new StreamReader(s))
                        codes = r.ReadToEnd().Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries);
                }
                int i = Array.IndexOf(codes, country.ToLowerInvariant());
                if (i >= 0)
                    img = sheet.Clone(new Rectangle((i % Cols) * W, (i / Cols) * H, W, H), sheet.PixelFormat);
            }
            catch
            {
                img = null;
            }
            cache[country] = img;
            return img;
        }
    }
}
