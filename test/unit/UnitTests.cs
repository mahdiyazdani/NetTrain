// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
// Logic checks that need no admin rights or network. Built and run by build-unit-tests.cmd and the GitHub workflow.
using System; using System.Linq; using System.Reflection; using System.IO; using NetTrain;
static class UT {
  static int fails = 0;
  static void Eq(string name, object a, object b) { bool ok = Equals(a,b); Console.WriteLine((ok?"PASS ":"FAIL ") + name + (ok?"":"  got=" + a + " want=" + b)); if(!ok) fails++; }
  static int Main() {
    var sk = typeof(AppController).GetMethod("StableKey", BindingFlags.NonPublic|BindingFlags.Static);
    Func<string,string> K = p => (string)sk.Invoke(null, new object[]{p});
    Eq("squirrel path normalised", K(@"C:\Users\a\AppData\Local\slack\app-4.41.97\slack.exe"), @"C:\Users\a\AppData\Local\slack\*\slack.exe");
    Eq("squirrel versions match", K(@"C:\x\slack\app-4.41.97\slack.exe"), K(@"C:\x\slack\app-4.42.1\slack.exe"));
    Eq("webview2 4-part version", K(@"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\131.0.2903.86\msedgewebview2.exe"), @"C:\Program Files (x86)\Microsoft\EdgeWebView\Application\*\msedgewebview2.exe");
    Eq("plain path untouched", K(@"C:\Program Files\Google\Chrome\Application\chrome.exe"), null);
    Eq("bytes 0", Fmt.Bytes(0), "0 bytes");
    Eq("bytes KB", Fmt.Bytes(205824), "201 KB");
    Eq("bytes MB", Fmt.Bytes(58616627), "55.9 MB");
    Eq("bytes GB", Fmt.Bytes(3L*1024*1024*1024), "3.0 GB");
    Eq("rate idle", Fmt.Rate(0), "0 KB/s");
    Eq("rate KB", Fmt.Rate(3 * 1024), "3 KB/s");
    Eq("rate MB", Fmt.Rate(32.2 * 1024 * 1024), "32.2 MB/s");
    Func<string, string, PublicIp.Info> ip = (a, c) => new PublicIp.Info { Ip = a, Country = c };
    Eq("ip: same block is quiet", PublicIp.IsBigChange(ip("94.156.65.86", "DE"), ip("94.156.65.71", "DE")), false);
    Eq("ip: same /16 is quiet", PublicIp.IsBigChange(ip("94.156.65.86", "DE"), ip("94.156.12.3", "DE")), false);
    Eq("ip: new network notifies", PublicIp.IsBigChange(ip("94.156.65.86", "DE"), ip("185.220.101.4", "DE")), true);
    Eq("ip: new country notifies", PublicIp.IsBigChange(ip("94.156.65.86", "DE"), ip("94.156.65.71", "NL")), true);
    Eq("ip: v4 to v6 same country is quiet", PublicIp.IsBigChange(ip("94.156.65.86", "DE"), ip("2a02:8109:9c40::1", "DE")), false);
    Eq("ip: v6 prefix change notifies", PublicIp.IsBigChange(ip("2a02:8109:9c40::1", "DE"), ip("2a01:4f8:1::2", "DE")), true);
    Eq("ip: first lookup is quiet", PublicIp.IsBigChange(null, ip("94.156.65.86", "DE")), false);
    // addresses: the kernel's network-order IPv4 and a parsed one must be the same key
    var k1 = IpKey.V4(0x04030201); // 1.2.3.4 as the kernel hands it over (first octet in the low byte)
    var k2 = IpKey.From(System.Net.IPAddress.Parse("1.2.3.4"));
    Eq("ipkey v4 matches", k1.Equals(k2), true);
    Eq("ipkey v4 text", k1.ToString(), "1.2.3.4");
    Eq("ipkey mapped v6 is v4", IpKey.From(System.Net.IPAddress.Parse("::ffff:1.2.3.4")).Equals(k2), true);
    Eq("ipkey v6 roundtrip", IpKey.From(System.Net.IPAddress.Parse("2a02:8109:9c40::1")).ToString(), "2a02:8109:9c40::1");
    var dir = Path.Combine(Path.GetTempPath(), "ns-ut-" + Guid.NewGuid()); Settings.FolderOverride = dir; // never touches real settings
    var s = new Settings(); s.TripAllow.Add(@"C:\a.exe"); s.TripNetworks.Add("net:Home"); s.AutoTether=false; s.SavedOutbound.Add(new SavedAction{Profile=2,Action=1}); s.Period = Period.Today; s.Save();
    var l = Settings.Load();
    Eq("settings roundtrip allow", l.TripAllow.Count==1 && l.TripAllow[0]==@"C:\a.exe", true);
    Eq("settings roundtrip tether", l.AutoTether, false);
    Eq("settings remembers the period", l.Period, Period.Today);
    Eq("settings roundtrip saved", l.SavedOutbound.Count==1 && l.SavedOutbound[0].Action==1, true);
    var u = new Usage(); u.Add("net:Home", "Home", @"C:\a.exe", 100, 10); u.Add("net:Home", "Home", @"C:\A.EXE", 50, 5);
    u.Add("net:Hotspot", "My Hotspot", @"C:\a.exe", 7, 3); u.Save();
    Eq("usage session case-insensitive", u.For(Period.Session, "net:Home")[@"c:\a.exe"].Total, 165L);
    Eq("usage keeps download/upload apart", u.For(Period.Session, "net:Home")[@"c:\a.exe"].Down + "/" + u.For(Period.Session, "net:Home")[@"c:\a.exe"].Up, "150/15");
    Eq("usage counted per network", u.For(Period.Today, "net:Hotspot")[@"c:\a.exe"].Total, 10L);
    Eq("usage all networks adds up", u.For(Period.Today, null)[@"c:\a.exe"].Total, 175L);
    Eq("usage unknown network is empty", u.For(Period.Today, "net:Office").Count, 0);
    Eq("live period uses session totals", u.For(Period.Live, "net:Home")[@"c:\a.exe"].Total, 165L);
    Eq("networks listed, most used first", string.Join(",", u.Networks().Select(n => n.Label).ToArray()), "Home,My Hotspot");
    var forgot = u.Forget(@"C:\a.exe");
    Eq("forget clears every network", u.For(Period.Today, null).Count, 0);
    u.Restore(@"C:\a.exe", forgot);
    Eq("undo restores every network", u.For(Period.Today, "net:Hotspot")[@"c:\a.exe"].Total + u.For(Period.Session, "net:Home")[@"c:\a.exe"].Total, 175L);
    var u2 = new Usage(); u2.Load();
    Eq("usage today persisted", u2.For(Period.Today, "net:Home")[@"C:\a.exe"].Up, 15L);
    Eq("usage month persisted", u2.For(Period.Month, "net:Hotspot")[@"C:\a.exe"].Down, 7L);
    Eq("network names persisted", u2.LabelFor("net:Hotspot"), "My Hotspot");
    Eq("usage session not persisted", u2.For(Period.Session, null).Count, 0);
    // data limits and per-network lists (no firewall involved while the switch is off)
    var ctl = new AppController();
    ctl.S = new Settings();
    ctl.PrimaryNet = new Networks.Info { Key = "net:Hotspot", Label = "Hotspot" };
    ctl.Usage.Add("net:Hotspot", "Hotspot", @"C:\b.exe", 700L * 1024 * 1024, 0);
    ctl.SetLimit("net:Hotspot", 1024L * 1024 * 1024, false);
    Eq("limit stored", ctl.LimitFor("net:Hotspot") != null, true);
    Eq("limit not reached at 700 MB of 1 GB", ctl.OverLimit("net:Hotspot"), false);
    ctl.Usage.Add("net:Hotspot", "Hotspot", @"C:\b.exe", 400L * 1024 * 1024, 0);
    Eq("limit reached at 1.1 GB", ctl.OverLimit("net:Hotspot"), true);
    Eq("other networks unaffected", ctl.OverLimit("net:Home"), false);
    ctl.SetLimit("net:Hotspot", 0, false);
    Eq("limit removed", ctl.LimitFor("net:Hotspot") == null, true);

    ctl.SetTripAllowed(@"C:\slack.exe", true);              // shared list
    ctl.SetOwnList(true);                                   // Hotspot gets its own copy
    Eq("own list starts as a copy", ctl.TripAllow.Contains(@"C:\slack.exe"), true);
    ctl.SetTripAllowed(@"C:\zoom.exe", true);               // only on Hotspot
    ctl.PrimaryNet = new Networks.Info { Key = "net:Home", Label = "Home" };
    Eq("other networks use the shared list", ctl.TripAllow.Contains(@"C:\zoom.exe"), false);
    ctl.PrimaryNet = new Networks.Info { Key = "net:Hotspot", Label = "Hotspot" };
    Eq("own list kept per network", ctl.TripAllow.Contains(@"C:\zoom.exe"), true);
    Eq("own list saved", ctl.S.NetworkAllow.Count, 1);
    // Wi-Fi renamed by Windows with a number: usage merges back under the real name
    Eq("strip number from network name", Networks.StripNumber("ID97 3"), "ID97");
    Eq("keep names without a number", Networks.StripNumber("Home"), "Home");
    var u3 = new Usage();
    u3.Add("net:ID97 2", "ID97 2", @"C:\a.exe", 100, 0);
    u3.Add("net:ID97 3", "ID97 3", @"C:\a.exe", 50, 0);
    u3.RenameNetwork("net:ID97 2", "net:ID97", "ID97");
    u3.RenameNetwork("net:ID97 3", "net:ID97", "ID97");
    Eq("renamed networks merge", u3.For(Period.Today, "net:ID97")[@"C:\a.exe"].Total, 150L);
    Eq("old names gone", u3.NetworkKeys().Count, 1);
    Directory.Delete(dir, true);
    Console.WriteLine(fails==0 ? "ALL PASS" : fails + " FAILED"); return fails;
  }
}
