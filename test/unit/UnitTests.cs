// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
// Logic checks that need no admin rights or network. Built and run by build-unit-tests.cmd and the GitHub workflow.
using System; using System.Reflection; using System.IO; using NetTrain;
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
    var dir = Path.Combine(Path.GetTempPath(), "ns-ut-" + Guid.NewGuid()); Settings.FolderOverride = dir; // never touches real settings
    var s = new Settings(); s.TripAllow.Add(@"C:\a.exe"); s.TripNetworks.Add("net:Home"); s.AutoTether=false; s.SavedOutbound.Add(new SavedAction{Profile=2,Action=1}); s.Save();
    var l = Settings.Load();
    Eq("settings roundtrip allow", l.TripAllow.Count==1 && l.TripAllow[0]==@"C:\a.exe", true);
    Eq("settings roundtrip tether", l.AutoTether, false);
    Eq("settings roundtrip saved", l.SavedOutbound.Count==1 && l.SavedOutbound[0].Action==1, true);
    var u = new Usage(); u.Add(@"C:\a.exe", 100, 10); u.Add(@"C:\A.EXE", 50, 5); u.Save();
    Eq("usage session case-insensitive", u.For(Period.Session)[@"c:\a.exe"].Total, 165L);
    Eq("usage keeps download/upload apart", u.For(Period.Session)[@"c:\a.exe"].Down + "/" + u.For(Period.Session)[@"c:\a.exe"].Up, "150/15");
    Eq("live period uses session totals", u.For(Period.Live)[@"c:\a.exe"].Total, 165L);
    var u2 = new Usage(); u2.Load();
    Eq("usage today persisted", u2.For(Period.Today)[@"C:\a.exe"].Up, 15L);
    Eq("usage month persisted", u2.For(Period.Month)[@"C:\a.exe"].Down, 150L);
    Eq("usage session not persisted", u2.For(Period.Session).Count, 0);
    Directory.Delete(dir, true);
    Console.WriteLine(fails==0 ? "ALL PASS" : fails + " FAILED"); return fails;
  }
}
