// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Serialization;

namespace NetTrain
{
    public enum Period { Live, Session, Today, Month }

    public class Amount
    {
        public long Down, Up;
        public long Total { get { return Down + Up; } }
    }

    public class UsageEntry
    {
        public string Path;
        public long Down;
        public long Up;
    }

    public class UsageDay
    {
        public string Date;    // yyyy-MM-dd
        public string Network; // network key, e.g. "net:MyHotspot"
        public List<UsageEntry> Apps = new List<UsageEntry>();
    }

    public class NetworkName
    {
        public string Key;
        public string Label;
    }

    public class UsageFile
    {
        public List<NetworkName> Networks = new List<NetworkName>();
        public List<UsageDay> Days = new List<UsageDay>();
    }

    // Per-app download/upload totals, kept separately for every network (Wi-Fi name, tethering, ...),
    // for the current session and per day (last ~2 months on disk). A null network means "all networks".
    class Usage
    {
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
        public const string NoNetwork = "none";

        // network -> app -> amount
        readonly Dictionary<string, Dictionary<string, Amount>> session = new Dictionary<string, Dictionary<string, Amount>>(Cmp);
        // date -> network -> app -> amount
        readonly Dictionary<string, Dictionary<string, Dictionary<string, Amount>>> days =
            new Dictionary<string, Dictionary<string, Dictionary<string, Amount>>>();
        readonly Dictionary<string, string> labels = new Dictionary<string, string>(Cmp);
        bool dirty;

        static string FilePath
        {
            get { return Path.Combine(Settings.Folder, "usage-by-network.xml"); }
        }

        static string Today
        {
            get { return DateTime.Now.ToString("yyyy-MM-dd"); }
        }

        static TValue Get<TValue>(Dictionary<string, TValue> d, string key, Func<TValue> make)
        {
            TValue v;
            if (!d.TryGetValue(key, out v)) { v = make(); d[key] = v; }
            return v;
        }

        static Dictionary<string, Amount> NewApps() { return new Dictionary<string, Amount>(Cmp); }
        static Dictionary<string, Dictionary<string, Amount>> NewNets() { return new Dictionary<string, Dictionary<string, Amount>>(Cmp); }

        static void Bump(Dictionary<string, Amount> d, string key, long down, long up)
        {
            var a = Get(d, key, () => new Amount());
            a.Down += down;
            a.Up += up;
        }

        public void Add(string network, string label, string path, long down, long up)
        {
            if (string.IsNullOrEmpty(network)) { network = NoNetwork; label = "No network"; }
            if (label != null) labels[network] = label;
            Bump(Get(session, network, NewApps), path, down, up);
            Bump(Get(Get(days, Today, NewNets), network, NewApps), path, down, up);
            dirty = true;
        }

        public string LabelFor(string network)
        {
            string l;
            return network != null && labels.TryGetValue(network, out l) ? l : network;
        }

        // Networks that have any usage on record, most-used first.
        public List<NetworkName> Networks()
        {
            var totals = new Dictionary<string, long>(Cmp);
            foreach (var day in days.Values)
                foreach (var net in day)
                {
                    long t;
                    totals.TryGetValue(net.Key, out t);
                    totals[net.Key] = t + net.Value.Values.Sum(a => a.Total);
                }
            return totals.Where(kv => kv.Value > 0)
                .OrderByDescending(kv => kv.Value)
                .Select(kv => new NetworkName { Key = kv.Key, Label = LabelFor(kv.Key) })
                .ToList();
        }

        static void MergeInto(Dictionary<string, Amount> into, Dictionary<string, Amount> apps)
        {
            foreach (var a in apps) Bump(into, a.Key, a.Value.Down, a.Value.Up);
        }

        // Per-app totals for a period, on one network (or all networks when network is null).
        public Dictionary<string, Amount> For(Period p, string network)
        {
            var result = NewApps();
            Action<Dictionary<string, Dictionary<string, Amount>>> take = nets =>
            {
                if (network == null) { foreach (var n in nets.Values) MergeInto(result, n); }
                else
                {
                    Dictionary<string, Amount> apps;
                    if (nets.TryGetValue(network, out apps)) MergeInto(result, apps);
                }
            };

            if (p == Period.Session || p == Period.Live) take(session);
            else if (p == Period.Today)
            {
                Dictionary<string, Dictionary<string, Amount>> today;
                if (days.TryGetValue(Today, out today)) take(today);
            }
            else
            {
                string prefix = DateTime.Now.ToString("yyyy-MM");
                foreach (var kv in days)
                    if (kv.Key.StartsWith(prefix)) take(kv.Value);
            }
            return result;
        }

        // ---------- history ----------

        public static string DateKey(DateTime d) { return d.ToString("yyyy-MM-dd"); }

        // Per-app totals for one day.
        public Dictionary<string, Amount> ForDay(string date, string network)
        {
            var result = NewApps();
            Dictionary<string, Dictionary<string, Amount>> nets;
            if (!days.TryGetValue(date, out nets)) return result;
            if (network == null) { foreach (var n in nets.Values) MergeInto(result, n); }
            else
            {
                Dictionary<string, Amount> apps;
                if (nets.TryGetValue(network, out apps)) MergeInto(result, apps);
            }
            return result;
        }

        // Per-app totals for a range of days, inclusive.
        public Dictionary<string, Amount> ForRange(DateTime from, DateTime to, string network)
        {
            var result = NewApps();
            for (var d = from.Date; d <= to.Date; d = d.AddDays(1))
                MergeInto(result, ForDay(DateKey(d), network));
            return result;
        }

        public long DayTotal(string date, string network)
        {
            return ForDay(date, network).Values.Sum(a => a.Total);
        }

#if PREVIEW
        public void AddOn(string date, string network, string label, string path, long down, long up)
        {
            labels[network] = label;
            Bump(Get(Get(days, date, NewNets), network, NewApps), path, down, up);
        }
#endif

        public List<string> NetworkKeys()
        {
            var keys = new HashSet<string>(session.Keys, Cmp);
            foreach (var day in days.Values) foreach (var k in day.Keys) keys.Add(k);
            return keys.ToList();
        }

        // Moves everything recorded under one network key to another (merging if both exist).
        public void RenameNetwork(string from, string to, string label)
        {
            if (Cmp.Equals(from, to)) return;
            Action<Dictionary<string, Dictionary<string, Amount>>> move = nets =>
            {
                Dictionary<string, Amount> apps;
                if (!nets.TryGetValue(from, out apps)) return;
                var target = Get(nets, to, NewApps);
                MergeInto(target, apps);
                nets.Remove(from);
            };
            move(session);
            foreach (var day in days.Values) move(day);
            labels.Remove(from);
            if (label != null) labels[to] = label;
            dirty = true;
        }

        public void ResetSession()
        {
            session.Clear();
        }

        // ---------- forget / undo ----------

        public class AppHistory
        {
            public class Piece
            {
                public string Date; // null = this session
                public string Network;
                public Amount Amount;
            }
            public List<Piece> Pieces = new List<Piece>();
        }

        public AppHistory Forget(string path)
        {
            var h = new AppHistory();
            Amount a;
            foreach (var net in session)
                if (net.Value.TryGetValue(path, out a)) h.Pieces.Add(new AppHistory.Piece { Network = net.Key, Amount = a });
            foreach (var p in h.Pieces) session[p.Network].Remove(path);

            foreach (var day in days)
                foreach (var net in day.Value)
                    if (net.Value.TryGetValue(path, out a)) h.Pieces.Add(new AppHistory.Piece { Date = day.Key, Network = net.Key, Amount = a });
            foreach (var p in h.Pieces.Where(x => x.Date != null)) days[p.Date][p.Network].Remove(path);

            dirty = true;
            return h;
        }

        public void Restore(string path, AppHistory h)
        {
            foreach (var p in h.Pieces)
            {
                var nets = p.Date == null ? session : Get(days, p.Date, NewNets);
                Bump(Get(nets, p.Network, NewApps), path, p.Amount.Down, p.Amount.Up);
            }
            dirty = true;
        }

        // Has the app used the network this session or today (on any network)?
        public bool HasAny(string path)
        {
            Amount a;
            foreach (var net in session.Values)
                if (net.TryGetValue(path, out a) && a.Total > 0) return true;
            Dictionary<string, Dictionary<string, Amount>> today;
            if (days.TryGetValue(Today, out today))
                foreach (var net in today.Values)
                    if (net.TryGetValue(path, out a) && a.Total > 0) return true;
            return false;
        }

        // ---------- disk ----------

        public void Load()
        {
            try
            {
                // Usage from before it was counted per network isn't carried over.
                string old = Path.Combine(Settings.Folder, "usage.xml");
                if (File.Exists(old)) File.Delete(old);
            }
            catch
            {
            }
            try
            {
                if (!File.Exists(FilePath)) return;
                UsageFile f;
                using (var s = File.OpenRead(FilePath))
                    f = (UsageFile)new XmlSerializer(typeof(UsageFile)).Deserialize(s);
                foreach (var n in f.Networks) labels[n.Key] = n.Label;
                foreach (var day in f.Days)
                {
                    var apps = Get(Get(days, day.Date, NewNets), day.Network ?? NoNetwork, NewApps);
                    foreach (var e in day.Apps) Bump(apps, e.Path, e.Down, e.Up);
                }
            }
            catch
            {
            }
        }

        public void Save()
        {
            if (!dirty) return;
            try
            {
                string cutoff = DateTime.Now.AddDays(-70).ToString("yyyy-MM-dd");
                var f = new UsageFile();
                var used = new HashSet<string>(Cmp);
                foreach (var day in days)
                {
                    if (string.CompareOrdinal(day.Key, cutoff) < 0) continue;
                    foreach (var net in day.Value)
                    {
                        var d = new UsageDay { Date = day.Key, Network = net.Key };
                        foreach (var app in net.Value)
                            if (app.Value.Total > 0) d.Apps.Add(new UsageEntry { Path = app.Key, Down = app.Value.Down, Up = app.Value.Up });
                        if (d.Apps.Count == 0) continue;
                        f.Days.Add(d);
                        used.Add(net.Key);
                    }
                }
                foreach (string key in used) f.Networks.Add(new NetworkName { Key = key, Label = LabelFor(key) });

                Directory.CreateDirectory(Settings.Folder);
                string tmp = FilePath + ".tmp";
                using (var s = File.Create(tmp))
                    new XmlSerializer(typeof(UsageFile)).Serialize(s, f);
                if (File.Exists(FilePath)) File.Delete(FilePath);
                File.Move(tmp, FilePath);
                dirty = false;
            }
            catch
            {
            }
        }
    }
}
