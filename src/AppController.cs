// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Forms;

namespace NetTrain
{
    class AppEntry
    {
        public string Path;
        public string Name;
        public bool Running;
        public bool Protected;   // Windows system process: can't be "always blocked"
        public bool HasNet;      // has open sockets right now
        public long Bytes;       // usage in the selected period (Down + Up)
        public long Down, Up;    // downloaded / uploaded in the selected period
        public double DownRate, UpRate; // smoothed live speed, bytes per second
        public List<int> Pids = new List<int>();
    }

    // All state and logic; the UI only reads from here and calls these methods.
    class AppController
    {
        static readonly StringComparer Cmp = StringComparer.OrdinalIgnoreCase;

        public Settings S;
        public HashSet<string> AlwaysBlocked = Firewall.NewSet();
        // Checked apps: one shared list, plus optional separate lists for specific networks.
        HashSet<string> globalAllow = Firewall.NewSet();
        readonly Dictionary<string, HashSet<string>> netAllow = new Dictionary<string, HashSet<string>>(Cmp);

        // The list that applies right now (the current network's own list, if it has one).
        public HashSet<string> TripAllow { get { return AllowFor(PrimaryNet); } }

        HashSet<string> AllowFor(Networks.Info net)
        {
            HashSet<string> own;
            if (net != null && netAllow.TryGetValue(net.Key, out own)) return own;
            return globalAllow;
        }

        public bool HasOwnList(string network)
        {
            return network != null && netAllow.ContainsKey(network);
        }

        void SaveAllowLists()
        {
            S.TripAllow = globalAllow.ToList();
            S.NetworkAllow = netAllow.Select(kv => new NetworkApps { Network = kv.Key, Apps = kv.Value.ToList() }).ToList();
            S.Save();
        }

        // Give the current network its own list (starting as a copy of the shared one), or go back to the shared list.
        public void SetOwnList(bool own)
        {
            if (PrimaryNet == null) return;
            var before = TripAllow;
            if (own) netAllow[PrimaryNet.Key] = new HashSet<string>(globalAllow, Cmp);
            else netAllow.Remove(PrimaryNet.Key);
            SaveAllowLists();
            ApplyAllowChange(before, TripAllow);
        }

        // Called when the list in force changes (network switch, own list on/off) while the switch is on.
        void ApplyAllowChange(HashSet<string> before, HashSet<string> after)
        {
            if (ReferenceEquals(before, after) || !S.TripMode || Busy) return;
            foreach (string app in before.Where(a => !after.Contains(a)).ToList()) ApplyAllowFirewall(app, false);
            foreach (string app in after.Where(a => !before.Contains(a)).ToList()) ApplyAllowFirewall(app, true);
            SyncRuleCount();
        }
        HashSet<string> tripBlocked = Firewall.NewSet();
        HashSet<string> tripBlockedPkgs = Firewall.NewSet();
        HashSet<string> scannedPkgs = Firewall.NewSet(); // Store apps that had their own allow rule at the last scan
        int lastRuleCount = -1;
        public List<string> BroadAllowRules = new List<string>(); // rules that let any app out; Trip Mode can't override them

        public Dictionary<string, AppEntry> Apps = new Dictionary<string, AppEntry>(Cmp);
        public List<Networks.Info> CurrentNets = new List<Networks.Info>();
        public Networks.Info PrimaryNet; // where traffic is counted right now

        // Which network's usage the meter shows: S.UsageNetwork "" = the current one, "*" = all.
        public string ViewNetwork
        {
            get
            {
                if (S.UsageNetwork == "*") return null;
                if (string.IsNullOrEmpty(S.UsageNetwork)) return PrimaryNet != null ? PrimaryNet.Key : Usage.NoNetwork;
                return S.UsageNetwork;
            }
        }

        public string ViewNetworkLabel
        {
            get
            {
                if (S.UsageNetwork == "*") return "All networks";
                if (string.IsNullOrEmpty(S.UsageNetwork)) return PrimaryNet != null ? PrimaryNet.Label : "No network";
                return Usage.LabelFor(S.UsageNetwork);
            }
        }
        public Usage Usage = new Usage();
        public Period Period = Period.Session;

        readonly Dictionary<int, string> pathCache = new Dictionary<int, string>();
        HashSet<int> prevLive = new HashSet<int>();
        readonly Dictionary<string, string> nameCache = new Dictionary<string, string>(Cmp);
        static readonly string selfPath = Application.ExecutablePath;

        // Live speeds: smoothed per app so the numbers glide instead of jumping with each ETW flush.
        readonly Dictionary<string, double[]> rates = new Dictionary<string, double[]>(Cmp);
        readonly Stopwatch rateClock = Stopwatch.StartNew();
        double lastRateTime;
        const double RateSmoothing = 1.2; // seconds

        string lastNetSignature;
        bool suppressAuto; // user turned Trip Mode off by hand while on a remembered network

        public void Init()
        {
            S = Settings.Load();
            Period = S.Period;
            Usage.Load();
            try { PrimaryNet = Networks.Primary(); } catch { }
            UpdateLocalAddresses();
            globalAllow = new HashSet<string>(S.TripAllow, Cmp);
            foreach (var na in S.NetworkAllow)
                if (!string.IsNullOrEmpty(na.Network)) netAllow[na.Network] = new HashSet<string>(na.Apps, Cmp);

            var state = Firewall.ReadState();
            AlwaysBlocked = state.Blocked;
            tripBlocked = state.TripBlocked;
            tripBlockedPkgs = state.TripBlockedPackages;

            if (S.TripMode)
            {
                // Re-apply so the firewall matches the saved state (safe to repeat).
                Firewall.EnableTripMode(S, TripAllow);
                PreBlock();
            }
            else if (state.TripAllowed.Count > 0 || state.TripBlocked.Count > 0 || state.TripBlockedPackages.Count > 0 || S.SavedOutbound.Count > 0)
            {
                // Leftovers from a crash while Trip Mode was being switched off.
                Firewall.DisableTripMode(S);
                tripBlocked.Clear();
                tripBlockedPkgs.Clear();
                S.Save();
            }
        }

        // ---------- blocked-attempt flashing ----------

        public event Action<string> BlockedAttempt; // app path; raised on the UI thread

        // When each app last tried to connect and was blocked; the flyout lists recent ones first.
        public readonly Dictionary<string, DateTime> LastBlocked = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        public static readonly TimeSpan RecentBlock = TimeSpan.FromMinutes(2);

        // When each allowed app last moved data. It counts as "active" for a few seconds after, so a browser
        // pausing between page loads doesn't bounce down the list and back.
        public readonly Dictionary<string, DateTime> LastActive = new Dictionary<string, DateTime>(StringComparer.OrdinalIgnoreCase);
        public const double ActiveRate = 512; // bytes/s
        public static readonly TimeSpan ActiveHold = TimeSpan.FromSeconds(10);

        public bool RecentlyActive(string path)
        {
            DateTime when;
            return LastActive.TryGetValue(path, out when) && DateTime.Now - when < ActiveHold;
        }

        public bool RecentlyBlocked(string path, out DateTime when)
        {
            return LastBlocked.TryGetValue(path, out when) && DateTime.Now - when < RecentBlock;
        }
        SynchronizationContext uiContext;
        bool watching;

        // Watches for blocked attempts only while the switch is on and the setting allows it.
        public void UpdateBlockWatch()
        {
            if (uiContext == null) uiContext = SynchronizationContext.Current;
            bool want = S.TripMode && S.FlashBlocked;
            if (want == watching) return;
            watching = want;
            var settings = S;
            ThreadPool.QueueUserWorkItem(_ =>
            {
                try
                {
                    if (want)
                    {
                        BlockWatch.EnableAudit(settings);
                        BlockWatch.Start(OnBlockedPid);
                    }
                    else
                    {
                        BlockWatch.Stop();
                        BlockWatch.RestoreAudit(settings);
                    }
                }
                catch
                {
                }
            });
        }

        void OnBlockedPid(int pid) // event log thread
        {
            var ui = uiContext;
            if (ui == null) return;
            ui.Post(_ =>
            {
                if (!S.TripMode) return;
                string path = PathFor(pid);
                if (path == null || IsProtected(path)) return; // Windows services retry constantly; don't flash for them
                LastBlocked[path] = DateTime.Now;
                if (BlockedAttempt != null) BlockedAttempt(path);
            }, null);
        }

        public void Shutdown()
        {
            if (watching)
            {
                watching = false;
                try { BlockWatch.Stop(); BlockWatch.RestoreAudit(S); } catch { }
            }
            Traffic.Stop();
            Usage.Save();
        }

        // While the switch is busy, the UI shows where it's going rather than where it was.
        public bool Busy { get; private set; }
        bool pendingOn;
        public bool ShownTripMode { get { return Busy ? pendingOn : S.TripMode; } }

        public bool IsAllowed(AppEntry a)
        {
            if (AlwaysBlocked.Contains(a.Path)) return false;
            if (ShownTripMode && !TripAllow.Contains(a.Path)) return false;
            return true;
        }

        // ---------- refresh ----------

        public void Refresh()
        {
            var stats = NetTables.Snapshot();
            var apps = new Dictionary<string, AppEntry>(Cmp);
            var live = new HashSet<int>();

            foreach (var p in Process.GetProcesses())
            {
                int pid = p.Id;
                p.Dispose();
                live.Add(pid);
                string path = PathFor(pid);
                if (path == null) continue;

                AppEntry e = Entry(apps, path, true);
                e.Pids.Add(pid);
                NetTables.PidStats s;
                if (stats.TryGetValue(pid, out s) && (s.Tcp + s.Udp + s.Listen) > 0) e.HasNet = true;
            }

            // Bytes since the last tick. Processes that exited since then are still in the cache.
            var tick = new Dictionary<string, long[]>(Cmp);
            foreach (var kv in Traffic.DrainSplit())
            {
                string path = PathFor(kv.Key);
                if (path == null) continue;
                Usage.Add(PrimaryNet != null ? PrimaryNet.Key : null, PrimaryNet != null ? PrimaryNet.Label : null,
                          path, kv.Value[0], kv.Value[1]);
                long[] t;
                if (!tick.TryGetValue(path, out t)) { t = new long[2]; tick[path] = t; }
                t[0] += kv.Value[0];
                t[1] += kv.Value[1];
            }
            UpdateRates(tick);

            foreach (var kv in Traffic.DrainRemote())
            {
                string path = PathFor(kv.Key.Pid);
                if (path == null) continue;
                var ips = Get(remoteByApp, path);
                long b;
                ips.TryGetValue(kv.Key.Ip, out b);
                ips[kv.Key.Ip] = b + kv.Value;
            }

            foreach (int pid in pathCache.Keys.ToList())
                if (!live.Contains(pid) && !prevLive.Contains(pid)) pathCache.Remove(pid);
            prevLive = live;

            var usage = Usage.For(Period, ViewNetwork);
            foreach (string path in AlwaysBlocked.Concat(TripAllow).Concat(S.ExtraApps).Concat(usage.Keys))
                Entry(apps, path, false);
            foreach (var a in apps.Values)
            {
                Amount am;
                if (usage.TryGetValue(a.Path, out am)) { a.Down = am.Down; a.Up = am.Up; a.Bytes = am.Total; }
                double[] r;
                if (rates.TryGetValue(a.Path, out r)) { a.DownRate = r[0]; a.UpRate = r[1]; }
                if (a.DownRate + a.UpRate >= ActiveRate && IsAllowed(a)) LastActive[a.Path] = DateTime.Now;
            }
            Apps = apps;

            // A forgotten app shows up again once it uses the network again.
            if (S.Hidden.Count > 0 && S.Hidden.RemoveAll(p => Usage.HasAny(p)) > 0) S.Save();

            CarryOverUpdatedApps();
            if (S.TripMode) EnforceTrip();
        }

        void UpdateRates(Dictionary<string, long[]> tick)
        {
            double now = rateClock.Elapsed.TotalSeconds;
            double dt = now - lastRateTime;
            lastRateTime = now;
            if (dt <= 0.05 || dt > 10) return; // first call, or the PC was asleep
            double alpha = 1 - Math.Exp(-dt / RateSmoothing);

            foreach (var kv in tick)
                if (!rates.ContainsKey(kv.Key)) rates[kv.Key] = new double[2];
            foreach (string path in rates.Keys.ToList())
            {
                long[] t;
                tick.TryGetValue(path, out t);
                var r = rates[path];
                for (int i = 0; i < 2; i++)
                {
                    double inst = t == null ? 0 : t[i] / dt;
                    r[i] += (inst - r[i]) * alpha;
                    if (r[i] < 16) r[i] = 0; // settle to a clean zero
                }
                if (r[0] == 0 && r[1] == 0 && t == null) rates.Remove(path);
            }
        }

        AppEntry Entry(Dictionary<string, AppEntry> apps, string path, bool running)
        {
            AppEntry e;
            if (!apps.TryGetValue(path, out e))
            {
                e = new AppEntry { Path = path, Name = DisplayName(path), Protected = IsProtected(path) };
                apps[path] = e;
            }
            if (running) e.Running = true;
            return e;
        }

        string PathFor(int pid)
        {
            string path;
            if (!pathCache.TryGetValue(pid, out path))
            {
                path = NetTables.ProcessPath(pid);
                pathCache[pid] = path;
            }
            return path;
        }

        // Apps that ship their own "allow outbound" firewall rule would slip past Trip Mode's
        // default-block, so any app that shows up on the network gets an explicit block too.
        void EnforceTrip()
        {
            if (Busy) return; // the background switch owns the Trip Mode rules right now

            // A new firewall rule appeared (e.g. an app was installed while Trip Mode is on): rescan.
            try
            {
                if (Firewall.RuleCount() != lastRuleCount) PreBlock();
            }
            catch
            {
            }

            var kill = new HashSet<int>();
            foreach (var a in Apps.Values)
            {
                if (!a.Running || !a.HasNet || a.Protected || TripAllow.Contains(a.Path)) continue;
                if (Cmp.Equals(a.Path, selfPath)) continue;
                if (tripBlocked.Add(a.Path))
                {
                    try { Firewall.SetTripBlocked(a.Path, true); }
                    catch { tripBlocked.Remove(a.Path); continue; }
                    foreach (int pid in a.Pids) kill.Add(pid);
                }
            }
            NetTables.KillTcp(kill);
            SyncRuleCount();
        }

        // Blocks every app and Store app that has its own "allow outbound" rule, before it can connect.
        void PreBlock()
        {
            var res = Firewall.PreBlockOwnAllowRules(TripAllow, p => IsProtected(p), tripBlocked, tripBlockedPkgs);
            scannedPkgs = res.Scan.Packages;
            BroadAllowRules = res.Scan.Broad;
            SyncRuleCount();
        }

        // Our own rule changes shouldn't trigger a rescan.
        void SyncRuleCount()
        {
            try { lastRuleCount = Firewall.RuleCount(); } catch { }
        }

        // Many apps install into a versioned folder that changes on every update
        // (Slack/Discord: ...\app-4.41.97\slack.exe, WebView2/Chrome-style: ...\131.0.2903.86\x.exe).
        // The firewall needs exact paths, so when a new version starts, copy the old version's settings to it.
        static readonly Regex VersionDir = new Regex(@"\\(app-)?\d+(\.\d+){1,3}\\", RegexOptions.IgnoreCase);

        static string StableKey(string path)
        {
            string k = VersionDir.Replace(path, @"\*\");
            return k == path ? null : k;
        }

        void CarryOverUpdatedApps()
        {
            foreach (var a in Apps.Values.ToList())
            {
                if (!a.Running) continue;
                string key = StableKey(a.Path);
                if (key == null) continue;
                try
                {
                    if (!TripAllow.Contains(a.Path) && TripAllow.Any(p => Cmp.Equals(StableKey(p), key)))
                        SetTripAllowed(a.Path, true);
                    if (!AlwaysBlocked.Contains(a.Path) && AlwaysBlocked.Any(p => Cmp.Equals(StableKey(p), key)))
                        SetAlwaysBlocked(a.Path, true);
                }
                catch
                {
                }
            }
        }

        string DisplayName(string path)
        {
            string n;
            if (nameCache.TryGetValue(path, out n)) return n;
            string file = Path.GetFileName(path);
            if (Cmp.Equals(file, "svchost.exe")) n = "Windows services";
            else
            {
                try
                {
                    var v = FileVersionInfo.GetVersionInfo(path);
                    n = !string.IsNullOrWhiteSpace(v.FileDescription) ? v.FileDescription.Trim()
                      : !string.IsNullOrWhiteSpace(v.ProductName) ? v.ProductName.Trim() : null;
                }
                catch
                {
                }
                if (string.IsNullOrEmpty(n)) n = Path.GetFileNameWithoutExtension(path);
            }
            nameCache[path] = n;
            return n;
        }

        static readonly string[] SystemFiles = { "svchost.exe", "lsass.exe", "services.exe", "wininit.exe", "csrss.exe", "smss.exe" };

        public static bool IsProtected(string path)
        {
            if (Cmp.Equals(path, selfPath)) return true;
            string win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            if (!path.StartsWith(win, StringComparison.OrdinalIgnoreCase)) return false;
            string file = Path.GetFileName(path);
            return SystemFiles.Any(f => Cmp.Equals(f, file));
        }

        HashSet<int> PidsOf(Func<AppEntry, bool> pick)
        {
            var pids = new HashSet<int>();
            foreach (var a in Apps.Values)
                if (a.Running && pick(a)) foreach (int pid in a.Pids) pids.Add(pid);
            return pids;
        }

        // ---------- actions (may throw; the UI shows the error) ----------

        public void SetAlwaysBlocked(string path, bool blocked)
        {
            Firewall.SetBlocked(path, blocked);
            if (blocked)
            {
                AlwaysBlocked.Add(path);
                NetTables.KillTcp(PidsOf(a => Cmp.Equals(a.Path, path)));
            }
            else
            {
                AlwaysBlocked.Remove(path);
            }
            SyncRuleCount();
        }

        public void SetTripAllowed(string path, bool allowed)
        {
            if (allowed) TripAllow.Add(path); else TripAllow.Remove(path);
            SaveAllowLists();
            if (!S.TripMode) return;
            ApplyAllowFirewall(path, allowed);
            SyncRuleCount();
        }

        // Firewall side of checking/unchecking one app while the switch is on.
        void ApplyAllowFirewall(string path, bool allowed)
        {
            Firewall.SetTripAllowed(path, allowed);
            if (allowed && tripBlocked.Remove(path)) Firewall.SetTripBlocked(path, false);
            string sid = Packages.SidForPath(path);
            if (allowed && sid != null && tripBlockedPkgs.Remove(sid)) Firewall.SetTripBlockedPackage(sid, false);
            if (!allowed)
            {
                if (!IsProtected(path) && tripBlocked.Add(path)) Firewall.SetTripBlocked(path, true);
                if (sid != null && scannedPkgs.Contains(sid) && tripBlockedPkgs.Add(sid)) Firewall.SetTripBlockedPackage(sid, true);
                NetTables.KillTcp(PidsOf(x => Cmp.Equals(x.Path, path)));
            }
        }

        public void SetTripMode(bool on, bool automatic)
        {
            if (on)
            {
                Firewall.EnableTripMode(S, TripAllow);
                PreBlock();
                S.TripMode = true;
                S.AutoTripActive = automatic;
                S.Save();
                Usage.ResetSession();
                Refresh(); // adds explicit blocks for apps on the network
                NetTables.KillTcp(PidsOf(a => !a.Protected && !TripAllow.Contains(a.Path)));
            }
            else
            {
                Firewall.DisableTripMode(S);
                tripBlocked.Clear();
                tripBlockedPkgs.Clear();
                scannedPkgs.Clear();
                BroadAllowRules = new List<string>();
                S.TripMode = false;
                S.AutoTripActive = false;
                S.Save();
            }
        }

        // Same as SetTripMode, but the firewall work runs on a background thread so the UI stays smooth.
        // done(error) is called back on the UI thread. Returns false if a switch is already in progress.
        public bool SetTripModeAsync(bool on, bool automatic, Action<Exception> done)
        {
            if (Busy || on == S.TripMode) return false;
            var ui = SynchronizationContext.Current;
            Busy = true;
            pendingOn = on;

            var allow = new HashSet<string>(TripAllow, Cmp);
            var blocked = new HashSet<string>(tripBlocked, Cmp);
            var blockedPkgs = new HashSet<string>(tripBlockedPkgs, Cmp);
            Firewall.PreBlockResult res = null;

            var worker = new Thread(() =>
            {
                Exception error = null;
                try
                {
                    if (on)
                    {
                        Firewall.EnableTripMode(S, allow);
                        res = Firewall.PreBlockOwnAllowRules(allow, IsProtected, blocked, blockedPkgs);
                    }
                    else
                    {
                        Firewall.DisableTripMode(S);
                    }
                }
                catch (Exception e)
                {
                    error = e;
                    if (on) { try { Firewall.DisableTripMode(S); } catch { } } // don't leave it half on
                }

                ui.Post(_ =>
                {
                    if (error == null)
                    {
                        if (on)
                        {
                            tripBlocked = blocked;
                            tripBlockedPkgs = blockedPkgs;
                            scannedPkgs = res.Scan.Packages;
                            BroadAllowRules = res.Scan.Broad;
                            S.TripMode = true;
                            S.AutoTripActive = automatic;
                            Usage.ResetSession();
                        }
                        else
                        {
                            tripBlocked.Clear();
                            tripBlockedPkgs.Clear();
                            scannedPkgs.Clear();
                            BroadAllowRules = new List<string>();
                            S.TripMode = false;
                            S.AutoTripActive = false;
                        }
                        try { S.Save(); } catch { }
                    }
                    Busy = false;
                    if (error == null && on)
                    {
                        try
                        {
                            Refresh(); // explicit blocks for apps on the network
                            NetTables.KillTcp(PidsOf(a => !a.Protected && !TripAllow.Contains(a.Path)));
                        }
                        catch
                        {
                        }
                    }
                    SyncRuleCount();
                    done(error);
                }, null);
            });
            worker.IsBackground = true;
            worker.SetApartmentState(ApartmentState.STA);
            worker.Name = "NetTrain switch";
            worker.Start();
            return true;
        }

        public bool SetTripModeByHand(bool on, Action<Exception> done)
        {
            if (Busy) return false;
            if (!on && OnTripNetwork()) suppressAuto = true; // don't switch straight back on
            return SetTripModeAsync(on, false, done);
        }

        public void AddApp(string path)
        {
            if (!S.ExtraApps.Contains(path, Cmp)) S.ExtraApps.Add(path);
            S.Save();
        }

        public class Forgotten
        {
            public string Path, Name;
            public bool WasBlocked, WasAdded;
            public List<string> CheckedIn = new List<string>(); // "" = the shared list, else a network key
            public Usage.AppHistory History;
        }

        // Removes the app's rules, checkbox and history, and hides it until it uses the network again.
        // Returns what's needed to undo it.
        public Forgotten Forget(string path)
        {
            AppEntry e;
            var f = new Forgotten
            {
                Path = path,
                Name = Apps.TryGetValue(path, out e) ? e.Name : System.IO.Path.GetFileNameWithoutExtension(path),
                WasBlocked = AlwaysBlocked.Contains(path),
                WasAdded = S.ExtraApps.Contains(path, Cmp)
            };
            if (globalAllow.Contains(path)) f.CheckedIn.Add("");
            foreach (var kv in netAllow) if (kv.Value.Contains(path)) f.CheckedIn.Add(kv.Key);
            if (f.WasBlocked) SetAlwaysBlocked(path, false);
            if (TripAllow.Contains(path)) SetTripAllowed(path, false); // the list in force: also updates the firewall
            globalAllow.Remove(path);
            foreach (var set in netAllow.Values) set.Remove(path);
            SaveAllowLists();
            S.ExtraApps.RemoveAll(x => Cmp.Equals(x, path));
            f.History = Usage.Forget(path);
            rates.Remove(path);
            if (!S.Hidden.Contains(path, Cmp)) S.Hidden.Add(path);
            S.Save();
            Apps.Remove(path);
            return f;
        }

        public void Undo(Forgotten f)
        {
            S.Hidden.RemoveAll(x => Cmp.Equals(x, f.Path));
            if (f.WasAdded && !S.ExtraApps.Contains(f.Path, Cmp)) S.ExtraApps.Add(f.Path);
            Usage.Restore(f.Path, f.History);
            foreach (string key in f.CheckedIn)
            {
                if (key == "") globalAllow.Add(f.Path);
                else { HashSet<string> set; if (netAllow.TryGetValue(key, out set)) set.Add(f.Path); }
            }
            SaveAllowLists();
            if (TripAllow.Contains(f.Path) && S.TripMode) { ApplyAllowFirewall(f.Path, true); SyncRuleCount(); }
            if (f.WasBlocked) SetAlwaysBlocked(f.Path, true);
            S.Save();
        }

        public bool IsHidden(string path)
        {
            return S.Hidden.Count > 0 && S.Hidden.Contains(path, Cmp);
        }

        public void ResetEverything()
        {
            Firewall.ResetAll(S);
            BlockWatch.Stop();
            watching = false;
            BlockWatch.RestoreAudit(S);
            AlwaysBlocked.Clear();
            tripBlocked.Clear();
            tripBlockedPkgs.Clear();
            BroadAllowRules = new List<string>();
            S.TripMode = false;
            S.AutoTripActive = false;
            S.Save();
        }

        // ---------- domains ----------

        // app -> remote address -> bytes, since NetTrain started
        readonly Dictionary<string, Dictionary<IpKey, long>> remoteByApp = new Dictionary<string, Dictionary<IpKey, long>>(Cmp);

        static Dictionary<IpKey, long> Get(Dictionary<string, Dictionary<IpKey, long>> d, string key)
        {
            Dictionary<IpKey, long> v;
            if (!d.TryGetValue(key, out v)) { v = new Dictionary<IpKey, long>(); d[key] = v; }
            return v;
        }

        public class DomainUse
        {
            public string Name;     // a domain, or the IP address if we don't know its name
            public bool IsName;
            public long Bytes;
            public int Addresses;   // how many IPs were merged into this name
        }

        // Servers an app talked to, merged by domain name, biggest first.
        public List<DomainUse> DomainsFor(string path)
        {
            Dictionary<IpKey, long> ips;
            var result = new Dictionary<string, DomainUse>(Cmp);
            if (remoteByApp.TryGetValue(path, out ips))
            {
                foreach (var kv in ips)
                {
                    string name = Traffic.NameFor(kv.Key);
                    string key = name ?? kv.Key.ToString();
                    DomainUse d;
                    if (!result.TryGetValue(key, out d)) { d = new DomainUse { Name = key, IsName = name != null }; result[key] = d; }
                    d.Bytes += kv.Value;
                    d.Addresses++;
                }
            }
            return result.Values.OrderByDescending(d => d.Bytes).ToList();
        }

#if PREVIEW
        public void PreviewDomain(string path, System.Net.IPAddress ip, long bytes)
        {
            Get(remoteByApp, path)[IpKey.From(ip)] = bytes;
        }
#endif

        public string NameFor(string path)
        {
            return DisplayName(path);
        }

        static void UpdateLocalAddresses()
        {
            try
            {
                var all = new List<System.Net.IPAddress>();
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                    foreach (var u in ni.GetIPProperties().UnicastAddresses) all.Add(u.Address);
                Traffic.SetLocalAddresses(all);
            }
            catch
            {
            }
        }

        // Windows sometimes adds a number to a Wi-Fi's name ("ID97 2", "ID97 3"). Wi-Fi now goes by its SSID,
        // so anything recorded or set up under a numbered name is folded into the plain one.
        void MergeNumberedNames(Networks.Info wifi)
        {
            if (wifi == null || !wifi.IsWifi || string.IsNullOrEmpty(wifi.Ssid)) return;
            var pattern = new Regex("^net:" + Regex.Escape(wifi.Ssid) + @"\s+\d+$", RegexOptions.IgnoreCase);
            bool changed = false;

            foreach (string key in Usage.NetworkKeys().Where(k => pattern.IsMatch(k)).ToList())
            {
                Usage.RenameNetwork(key, wifi.Key, wifi.Label);
                changed = true;
            }
            for (int i = 0; i < S.TripNetworks.Count; i++)
                if (pattern.IsMatch(S.TripNetworks[i])) { S.TripNetworks[i] = wifi.Key; changed = true; }
            S.TripNetworks = S.TripNetworks.Distinct(Cmp).ToList();
            foreach (var l in S.Limits.Where(l => pattern.IsMatch(l.Network ?? "")).ToList())
            {
                if (S.Limits.Any(x => Cmp.Equals(x.Network, wifi.Key))) S.Limits.Remove(l);
                else l.Network = wifi.Key;
                changed = true;
            }
            foreach (string key in netAllow.Keys.Where(k => pattern.IsMatch(k)).ToList())
            {
                HashSet<string> target;
                if (!netAllow.TryGetValue(wifi.Key, out target)) netAllow[wifi.Key] = netAllow[key];
                else target.UnionWith(netAllow[key]);
                netAllow.Remove(key);
                changed = true;
            }
            if (pattern.IsMatch(S.UsageNetwork ?? "")) { S.UsageNetwork = wifi.Key; changed = true; }
            if (changed) { SaveAllowLists(); Usage.Save(); }
        }

        // ---------- data limits ----------

        public DataLimit LimitFor(string network)
        {
            return network == null ? null : S.Limits.FirstOrDefault(l => Cmp.Equals(l.Network, network));
        }

        // bytes <= 0 removes the limit
        public void SetLimit(string network, long bytes, bool daily)
        {
            S.Limits.RemoveAll(l => Cmp.Equals(l.Network, network));
            if (bytes > 0) S.Limits.Add(new DataLimit { Network = network, Bytes = bytes, Daily = daily });
            S.LimitAlerts.RemoveAll(a => a.StartsWith(network + "|", StringComparison.OrdinalIgnoreCase));
            S.Save();
        }

        public long UsedForLimit(DataLimit l)
        {
            return Usage.For(l.Daily ? Period.Today : Period.Month, l.Network).Values.Sum(a => a.Total);
        }

        public bool OverLimit(string network)
        {
            var l = LimitFor(network);
            return l != null && l.Bytes > 0 && UsedForLimit(l) >= l.Bytes;
        }

        // Called after every refresh. Warns once at 80%, and at 100% turns the switch on (only checked apps keep
        // working). It turns off again when you leave that network or the period rolls over.
        public void CheckLimits(Action<string, string> notify, Action<Exception> switched)
        {
            if (PrimaryNet == null) return;
            var l = LimitFor(PrimaryNet.Key);
            if (l == null || l.Bytes <= 0) return;
            long used = UsedForLimit(l);
            double share = used / (double)l.Bytes;
            string id = PrimaryNet.Key + "|" + (l.Daily ? DateTime.Now.ToString("yyyy-MM-dd") : DateTime.Now.ToString("yyyy-MM"));
            string when = l.Daily ? " today" : " this month";

            if (share >= 1)
            {
                if (MarkAlert(id + "|100"))
                    notify("Data limit reached", "You've used " + Fmt.Bytes(used) + " of " + Fmt.Bytes(l.Bytes) + " on " + PrimaryNet.Label + when +
                           (S.TripMode ? "." : ". NetTrain is on now, so only checked apps can connect."));
                if (!S.TripMode && !Busy && !suppressAuto) SetTripModeAsync(true, true, switched);
            }
            else if (share >= 0.8 && MarkAlert(id + "|80"))
            {
                notify("80% of your data limit", Fmt.Bytes(used) + " of " + Fmt.Bytes(l.Bytes) + " used on " + PrimaryNet.Label + when + ".");
            }
        }

        bool MarkAlert(string key)
        {
            if (S.LimitAlerts.Contains(key, Cmp)) return false;
            S.LimitAlerts.Add(key);
            if (S.LimitAlerts.Count > 60) S.LimitAlerts.RemoveRange(0, S.LimitAlerts.Count - 60);
            S.Save();
            return true;
        }

        // ---------- automatic Trip Mode per network ----------

        bool OnTripNetwork()
        {
            return CurrentNets.Any(n => S.TripNetworks.Contains(n.Key, Cmp) || (S.AutoTether && n.IsTether) || OverLimit(n.Key));
        }

        // Starts switching on/off when you join or leave a remembered network.
        // switched(message, error) is called on the UI thread once the switch has finished.
        public void CheckNetworks(Action<string, Exception> switched)
        {
            CurrentNets = Networks.Current();
            var allowBefore = TripAllow;
            try { PrimaryNet = Networks.Primary(); } catch { }
            foreach (var n in CurrentNets) MergeNumberedNames(n);
            UpdateLocalAddresses();
            ApplyAllowChange(allowBefore, TripAllow); // a network with its own checked apps
            string sig = string.Join("|", CurrentNets.Select(n => n.Key).OrderBy(k => k).ToArray());
            if (sig != lastNetSignature)
            {
                lastNetSignature = sig;
                suppressAuto = false;
            }

            if (Busy) return;
            bool onTrip = OnTripNetwork();
            if (onTrip && !S.TripMode && !suppressAuto)
            {
                var n = CurrentNets.First(x => S.TripNetworks.Contains(x.Key, Cmp) || (S.AutoTether && x.IsTether) || OverLimit(x.Key));
                string msg = "Turned on for " + n.Label + ". Only checked apps can use the internet.";
                SetTripModeAsync(true, true, e => switched(msg, e));
            }
            else if (!onTrip && S.TripMode && S.AutoTripActive)
            {
                SetTripModeAsync(false, false, e => switched("Turned off. You left the network it was turned on for.", e));
            }
        }

        public void ToggleTripNetwork(string key)
        {
            int i = S.TripNetworks.FindIndex(x => Cmp.Equals(x, key));
            if (i >= 0) S.TripNetworks.RemoveAt(i); else S.TripNetworks.Add(key);
            suppressAuto = false;
            S.Save();
        }

        public void ToggleAutoTether()
        {
            S.AutoTether = !S.AutoTether;
            suppressAuto = false;
            S.Save();
        }
    }
}
