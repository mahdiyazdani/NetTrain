// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.IO;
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
        public long Bytes; // total; also read from files written before down/up were split
    }

    public class UsageDay
    {
        public string Date; // yyyy-MM-dd
        public List<UsageEntry> Apps = new List<UsageEntry>();
    }

    public class UsageFile
    {
        public List<UsageDay> Days = new List<UsageDay>();
    }

    // Per-app download/upload totals for the current session and per day (last ~2 months on disk).
    class Usage
    {
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;
        public Dictionary<string, Amount> Session = new Dictionary<string, Amount>(Cmp);
        readonly Dictionary<string, Dictionary<string, Amount>> days = new Dictionary<string, Dictionary<string, Amount>>();
        bool dirty;

        static string FilePath
        {
            get { return Path.Combine(Settings.Folder, "usage.xml"); }
        }

        static string Today
        {
            get { return DateTime.Now.ToString("yyyy-MM-dd"); }
        }

        public void Add(string path, long down, long up)
        {
            Bump(Session, path, down, up);
            Bump(Day(Today), path, down, up);
            dirty = true;
        }

        static void Bump(Dictionary<string, Amount> d, string key, long down, long up)
        {
            Amount a;
            if (!d.TryGetValue(key, out a)) { a = new Amount(); d[key] = a; }
            a.Down += down;
            a.Up += up;
        }

        Dictionary<string, Amount> Day(string date)
        {
            Dictionary<string, Amount> d;
            if (!days.TryGetValue(date, out d))
            {
                d = new Dictionary<string, Amount>(Cmp);
                days[date] = d;
            }
            return d;
        }

        // Everything recorded for one app, so Forget can be undone.
        public class AppHistory
        {
            public Amount Session;
            public Dictionary<string, Amount> Days = new Dictionary<string, Amount>();
        }

        public AppHistory Forget(string path)
        {
            var h = new AppHistory();
            Amount a;
            if (Session.TryGetValue(path, out a)) { h.Session = a; Session.Remove(path); }
            foreach (var day in days)
                if (day.Value.TryGetValue(path, out a)) { h.Days[day.Key] = a; day.Value.Remove(path); }
            dirty = true;
            return h;
        }

        public void Restore(string path, AppHistory h)
        {
            if (h.Session != null) Bump(Session, path, h.Session.Down, h.Session.Up);
            foreach (var kv in h.Days) Bump(Day(kv.Key), path, kv.Value.Down, kv.Value.Up);
            dirty = true;
        }

        public bool HasAny(string path)
        {
            Amount a;
            if (Session.TryGetValue(path, out a) && a.Total > 0) return true;
            return Day(Today).TryGetValue(path, out a) && a.Total > 0;
        }

        public void ResetSession()
        {
            Session.Clear();
        }

        public Dictionary<string, Amount> For(Period p)
        {
            if (p == Period.Session || p == Period.Live) return Session;
            if (p == Period.Today) return Day(Today);
            var month = new Dictionary<string, Amount>(Cmp);
            string prefix = DateTime.Now.ToString("yyyy-MM");
            foreach (var kv in days)
            {
                if (!kv.Key.StartsWith(prefix)) continue;
                foreach (var app in kv.Value) Bump(month, app.Key, app.Value.Down, app.Value.Up);
            }
            return month;
        }

        public void Load()
        {
            try
            {
                if (!File.Exists(FilePath)) return;
                UsageFile f;
                using (var s = File.OpenRead(FilePath))
                    f = (UsageFile)new XmlSerializer(typeof(UsageFile)).Deserialize(s);
                foreach (var day in f.Days)
                {
                    var d = Day(day.Date);
                    foreach (var e in day.Apps)
                    {
                        if (e.Down == 0 && e.Up == 0 && e.Bytes > 0) Bump(d, e.Path, e.Bytes, 0); // older file
                        else Bump(d, e.Path, e.Down, e.Up);
                    }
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
                foreach (var kv in days)
                {
                    if (string.CompareOrdinal(kv.Key, cutoff) < 0) continue;
                    var day = new UsageDay { Date = kv.Key };
                    foreach (var app in kv.Value)
                        day.Apps.Add(new UsageEntry { Path = app.Key, Down = app.Value.Down, Up = app.Value.Up, Bytes = app.Value.Total });
                    f.Days.Add(day);
                }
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
