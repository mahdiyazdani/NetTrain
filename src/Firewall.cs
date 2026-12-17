// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Reflection;

namespace NetTrain
{
    // Thin wrapper around the Windows Firewall COM API (HNetCfg.FwPolicy2).
    // Every rule NetTrain creates is put in the "NetTrain" group so it can be found and removed later.
    static class Firewall
    {
        public const string Group = "NetTrain";
        const string BlockOut = "NetTrain block (out): ";
        const string BlockIn = "NetTrain block (in): ";
        const string TripAllowPrefix = "NetTrain trip allow: ";
        const string TripBlockPrefix = "NetTrain trip block: ";
        const string TripBasePrefix = "NetTrain trip base: ";
        const string TripBlockPkgPrefix = "NetTrain trip block package: ";

        const int DirIn = 1, DirOut = 2;
        const int ActBlock = 0, ActAllow = 1;
        const int AllProfiles = 0x7FFFFFFF;
        const int ProtoTcp = 6, ProtoUdp = 17, ProtoAny = 256;
        public static readonly int[] Profiles = { 1, 2, 4 }; // domain, private, public

        // One COM object per thread, so the switch can do its (slow) firewall work on a background thread.
        [ThreadStatic] static object policyObj;

        static object PolicyObj
        {
            get
            {
                if (policyObj == null)
                    policyObj = Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FwPolicy2"));
                return policyObj;
            }
        }

        static dynamic Policy { get { return PolicyObj; } }

        static dynamic NewRule()
        {
            return Activator.CreateInstance(Type.GetTypeFromProgID("HNetCfg.FWRule"));
        }

        static object GetIndexed(string prop, int profile)
        {
            return PolicyObj.GetType().InvokeMember(prop, BindingFlags.GetProperty, null, PolicyObj, new object[] { profile });
        }

        static void SetIndexed(string prop, int profile, object value)
        {
            PolicyObj.GetType().InvokeMember(prop, BindingFlags.SetProperty, null, PolicyObj, new object[] { profile, value });
        }

        public class RuleState
        {
            public HashSet<string> Blocked = NewSet();
            public HashSet<string> TripAllowed = NewSet();
            public HashSet<string> TripBlocked = NewSet();
            public HashSet<string> TripBlockedPackages = NewSet();
        }

        public static HashSet<string> NewSet()
        {
            return new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        static List<string> OurRuleNames()
        {
            var names = new List<string>();
            object rules = Policy.Rules;
            foreach (dynamic r in ComUtil.Enumerate(rules))
            {
                string g = r.Grouping;
                if (g == Group)
                {
                    string n = r.Name;
                    names.Add(n);
                }
            }
            return names;
        }

        // Reads the current NetTrain rules back from the firewall. The app path is taken from the
        // rule name we wrote, because Windows may normalise ApplicationName.
        public static RuleState ReadState()
        {
            var s = new RuleState();
            foreach (string name in OurRuleNames())
            {
                if (name.StartsWith(BlockOut)) s.Blocked.Add(name.Substring(BlockOut.Length));
                else if (name.StartsWith(TripAllowPrefix)) s.TripAllowed.Add(name.Substring(TripAllowPrefix.Length));
                else if (name.StartsWith(TripBlockPrefix)) s.TripBlocked.Add(name.Substring(TripBlockPrefix.Length));
                else if (name.StartsWith(TripBlockPkgPrefix)) s.TripBlockedPackages.Add(name.Substring(TripBlockPkgPrefix.Length));
            }
            return s;
        }

        static bool Exists(string name)
        {
            try
            {
                object r = Policy.Rules.Item(name);
                return r != null;
            }
            catch
            {
                return false;
            }
        }

        public static int RuleCount()
        {
            return Policy.Rules.Count;
        }

        public static void RemoveRule(string name)
        {
            // Remove every rule with this name (normally one; loop guards against duplicates).
            for (int i = 0; i < 20 && Exists(name); i++)
                Policy.Rules.Remove(name);
        }

        static void AddAppRule(string name, string app, int dir, int action)
        {
            RemoveRule(name);
            dynamic r = NewRule();
            r.Name = name;
            r.Description = "Managed by NetTrain";
            r.ApplicationName = app;
            r.Protocol = ProtoAny;
            r.Direction = dir;
            r.Action = action;
            r.Profiles = AllProfiles;
            r.Grouping = Group;
            r.Enabled = true;
            Policy.Rules.Add(r);
        }

        static void AddServiceRule(string name, string service, int proto, string remotePorts, string localPorts)
        {
            RemoveRule(name);
            dynamic r = NewRule();
            r.Name = name;
            r.Description = "Managed by NetTrain (keeps DNS/DHCP working in Trip Mode)";
            r.ServiceName = service;
            r.Protocol = proto; // must be set before ports
            if (remotePorts != null) r.RemotePorts = remotePorts;
            if (localPorts != null) r.LocalPorts = localPorts;
            r.Direction = DirOut;
            r.Action = ActAllow;
            r.Profiles = AllProfiles;
            r.Grouping = Group;
            r.Enabled = true;
            Policy.Rules.Add(r);
        }

        public static void SetBlocked(string app, bool blocked)
        {
            if (blocked)
            {
                AddAppRule(BlockOut + app, app, DirOut, ActBlock);
                AddAppRule(BlockIn + app, app, DirIn, ActBlock);
            }
            else
            {
                RemoveRule(BlockOut + app);
                RemoveRule(BlockIn + app);
            }
        }

        public static void SetTripAllowed(string app, bool allowed)
        {
            if (allowed) AddAppRule(TripAllowPrefix + app, app, DirOut, ActAllow);
            else RemoveRule(TripAllowPrefix + app);
        }

        // Explicit block used during Trip Mode for apps that ship their own "allow outbound" rule,
        // which would otherwise get around the default-block policy. Block rules always win.
        public static void SetTripBlocked(string app, bool blocked)
        {
            if (blocked) AddAppRule(TripBlockPrefix + app, app, DirOut, ActBlock);
            else RemoveRule(TripBlockPrefix + app);
        }

        // Store (packaged) apps get their firewall rules by package SID instead of by path.
        public static void SetTripBlockedPackage(string sid, bool blocked)
        {
            string name = TripBlockPkgPrefix + sid;
            RemoveRule(name);
            if (!blocked) return;
            dynamic r = NewRule();
            r.Name = name;
            r.Description = "Managed by NetTrain";
            r.LocalAppPackageId = sid;
            r.Protocol = ProtoAny;
            r.Direction = DirOut;
            r.Action = ActBlock;
            r.Profiles = AllProfiles;
            r.Grouping = Group;
            r.Enabled = true;
            Policy.Rules.Add(r);
        }

        // Used by the self-test to imitate an app that installed its own "allow outbound" rule.
        public static void AddForeignAllowRule(string name, string group, string app)
        {
            RemoveRule(name);
            dynamic r = NewRule();
            r.Name = name;
            r.Description = "Temporary rule from the NetTrain self-test";
            r.ApplicationName = app;
            r.Protocol = ProtoAny;
            r.Direction = DirOut;
            r.Action = ActAllow;
            r.Profiles = AllProfiles;
            r.Grouping = group;
            r.Enabled = true;
            Policy.Rules.Add(r);
        }

        public class AllowScan
        {
            public HashSet<string> Apps = NewSet();      // apps with their own enabled "allow outbound" rule
            public HashSet<string> Packages = NewSet();  // same, for Store apps (package SIDs)
            public List<string> Broad = new List<string>(); // allow rules that apply to every app
        }

        // Finds every enabled "allow outbound" rule not made by NetTrain. Those would punch holes in
        // Trip Mode's default-block, so Trip Mode adds an explicit block for each app (block always wins).
        public static AllowScan ScanOutboundAllowRules()
        {
            var scan = new AllowScan();
            object rules = Policy.Rules;
            foreach (dynamic r in ComUtil.Enumerate(rules))
            {
                try
                {
                    bool enabled = r.Enabled;
                    int dir = r.Direction, action = r.Action;
                    if (!enabled || dir != DirOut || action != ActAllow) continue;
                    string g = r.Grouping;
                    if (g == Group) continue;

                    string app = r.ApplicationName;
                    string svc = r.ServiceName;
                    // Store-app rules name their app by package SID (INetFwRule3). If we can't read that
                    // property, we can't tell what the rule covers, so it's not counted as "any app" below.
                    string pkg = null;
                    bool pkgKnown = true;
                    try { pkg = r.LocalAppPackageId; }
                    catch
                    {
                        try
                        {
                            object o = r;
                            pkg = o.GetType().InvokeMember("LocalAppPackageId", BindingFlags.GetProperty, null, o, null) as string;
                        }
                        catch
                        {
                            pkgKnown = false;
                        }
                    }

                    if (!string.IsNullOrEmpty(app))
                    {
                        app = Environment.ExpandEnvironmentVariables(app);
                        if (!string.Equals(app, "System", StringComparison.OrdinalIgnoreCase)) scan.Apps.Add(app);
                    }
                    else if (!string.IsNullOrEmpty(pkg))
                    {
                        scan.Packages.Add(pkg);
                    }
                    else if (string.IsNullOrEmpty(svc) && pkgKnown)
                    {
                        int proto = r.Protocol;
                        if (proto == ProtoTcp || proto == ProtoUdp || proto == ProtoAny)
                        {
                            string n = r.Name;
                            scan.Broad.Add(n);
                        }
                    }
                }
                catch
                {
                }
            }
            return scan;
        }

        public class PreBlockResult
        {
            public AllowScan Scan;
            public int AddedApps, AddedPackages;
        }

        // Adds Trip Mode blocks for every app/package that has its own allow rule, except the checked ones.
        public static PreBlockResult PreBlockOwnAllowRules(ICollection<string> allowedApps, Func<string, bool> skipApp,
            HashSet<string> blockedApps, HashSet<string> blockedPackages)
        {
            var res = new PreBlockResult { Scan = ScanOutboundAllowRules() };
            var allowedPkgs = NewSet();
            foreach (string a in allowedApps)
            {
                string sid = Packages.SidForPath(a);
                if (sid != null) allowedPkgs.Add(sid);
            }
            var allowedSet = new HashSet<string>(allowedApps, StringComparer.OrdinalIgnoreCase);

            foreach (string app in res.Scan.Apps)
            {
                if (allowedSet.Contains(app) || skipApp(app) || blockedApps.Contains(app)) continue;
                SetTripBlocked(app, true);
                blockedApps.Add(app);
                res.AddedApps++;
            }
            foreach (string sid in res.Scan.Packages)
            {
                if (allowedPkgs.Contains(sid) || blockedPackages.Contains(sid)) continue;
                SetTripBlockedPackage(sid, true);
                blockedPackages.Add(sid);
                res.AddedPackages++;
            }
            return res;
        }

        static void AddTripBaseRules()
        {
            AddServiceRule(TripBasePrefix + "DNS (UDP)", "dnscache", ProtoUdp, "53", null);
            AddServiceRule(TripBasePrefix + "DNS (TCP)", "dnscache", ProtoTcp, "53", null);
            AddServiceRule(TripBasePrefix + "DHCP", "dhcp", ProtoUdp, "67", "68");
            AddServiceRule(TripBasePrefix + "DHCPv6", "dhcp", ProtoUdp, "547", "546");
            // NetTrain itself, so the public IP display keeps working (it's the only thing NetTrain sends).
            string self = System.Diagnostics.Process.GetCurrentProcess().MainModule.FileName;
            AddAppRule(TripBasePrefix + "NetTrain itself", self, DirOut, ActAllow);
        }

        public static int GetDefaultOutbound(int profile)
        {
            return Convert.ToInt32(GetIndexed("DefaultOutboundAction", profile));
        }

        public static void EnableTripMode(Settings s, IEnumerable<string> allowed)
        {
            // Remember the original defaults once. If they are already saved (e.g. after a crash
            // while Trip Mode was on), keep the old values instead of saving "Block".
            if (s.SavedOutbound.Count == 0)
            {
                foreach (int p in Profiles)
                    s.SavedOutbound.Add(new SavedAction { Profile = p, Action = GetDefaultOutbound(p) });
                s.Save();
            }

            // Allow rules first, so allowed apps don't drop for a moment when the default flips.
            AddTripBaseRules();
            foreach (string app in allowed) SetTripAllowed(app, true);

            foreach (int p in Profiles) SetIndexed("DefaultOutboundAction", p, ActBlock);
        }

        public static void DisableTripMode(Settings s)
        {
            RestoreOutbound(s);
            RemoveByPrefix(TripAllowPrefix, TripBlockPrefix, TripBasePrefix, TripBlockPkgPrefix);
        }

        static void RestoreOutbound(Settings s)
        {
            foreach (int p in Profiles)
            {
                int action = ActAllow;
                var saved = s.SavedOutbound.Find(x => x.Profile == p);
                if (saved != null) action = saved.Action;
                SetIndexed("DefaultOutboundAction", p, action);
            }
            s.SavedOutbound.Clear();
        }

        static void RemoveByPrefix(params string[] prefixes)
        {
            foreach (string name in OurRuleNames())
            {
                foreach (string pre in prefixes)
                {
                    if (name.StartsWith(pre)) { RemoveRule(name); break; }
                }
            }
        }

        // Emergency reset: restores normal internet access and deletes every NetTrain rule.
        public static void ResetAll(Settings s)
        {
            if (s.TripMode || s.SavedOutbound.Count > 0) RestoreOutbound(s);
            foreach (string name in OurRuleNames()) RemoveRule(name);
        }

        // Returns a warning if blocking can't work right now, otherwise null.
        public static string Warning()
        {
            try
            {
                int current = Policy.CurrentProfileTypes;
                foreach (int p in Profiles)
                {
                    if ((current & p) != 0 && !Convert.ToBoolean(GetIndexed("FirewallEnabled", p)))
                        return "Windows Firewall is off for this network, so nothing can be blocked. Turn it on in Windows Security.";
                }
                return null;
            }
            catch (Exception e)
            {
                return "Couldn't read Windows Firewall status: " + e.Message;
            }
        }
    }
}
