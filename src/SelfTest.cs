// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading;

namespace NetTrain
{
    // NetTrain.exe --selftest [--trip] [--report <file>]
    // Checks the Windows pieces NetTrain relies on and runs real block/unblock tests against curl.exe.
    // It never touches your saved settings, and only adds/removes rules for curl.exe.
    // --trip also tests Trip Mode: every app that's already running stays allowed, so only the
    // test's own curl.exe gets blocked, for a few seconds.
    static class SelfTest
    {
        const string Url = "https://www.microsoft.com/";
        const string BigUrl = "https://speed.cloudflare.com/__down?bytes=50000000"; // big file, IPv4 and IPv6
        const string SmallUrl = "https://speed.cloudflare.com/__down?bytes=1000";
        static StringBuilder log;
        static int failed, passed, warnings;

        static void Check(string name, bool ok, string detail)
        {
            string line = (ok ? "PASS  " : "FAIL  ") + name + (string.IsNullOrEmpty(detail) ? "" : "  (" + detail + ")");
            log.AppendLine(line);
            if (ok) passed++; else failed++;
        }

        // Known weak spot: reported, but doesn't fail the run.
        static void Warn(string name, string detail)
        {
            log.AppendLine("WARN  " + name + "  (" + detail + ")");
            warnings++;
        }

        static void Info(string text)
        {
            log.AppendLine("INFO  " + text);
        }

        static int Run(string curlArgs)
        {
            var psi = new ProcessStartInfo(CurlPath(), curlArgs) { UseShellExecute = false, CreateNoWindow = true };
            using (var p = Process.Start(psi))
            {
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        static Process StartSlowDownload(string ipFlag)
        {
            var psi = new ProcessStartInfo(CurlPath(), ipFlag + " -s -o NUL --limit-rate 64k --max-time 120 \"" + BigUrl + "\"")
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            return Process.Start(psi);
        }

        static long BytesFor(int pid, int ms)
        {
            long total = 0;
            var sw = Stopwatch.StartNew();
            do
            {
                Thread.Sleep(250);
                long b;
                if (Traffic.Drain().TryGetValue(pid, out b)) total += b;
            } while (sw.ElapsedMilliseconds < ms);
            return total;
        }

        // Starts a long, slow download, applies the block while it's running, and checks the download
        // really stops. strong = NetTrain promises this (FAIL if not); otherwise a known weak spot (WARN).
        // Returns false if the test couldn't run (and so the block was never applied).
        static bool OpenConnectionTest(string name, string ipFlag, Action<int> block, Action unblock, bool strong)
        {
            if (!Traffic.Running)
            {
                Info(name + ": skipped, it needs traffic counting to measure.");
                return false;
            }
            Process p = null;
            try
            {
                p = StartSlowDownload(ipFlag);
                Traffic.Drain();
                long before = BytesFor(p.Id, 3000);
                if (p.HasExited || before == 0)
                {
                    Info(name + ": skipped, couldn't start a long download (" + (p.HasExited ? "curl exit code " + p.ExitCode : "no data") + ").");
                    return false;
                }

                block(p.Id);
                Thread.Sleep(1500); // packets already in flight still land
                Traffic.Drain();
                long after = BytesFor(p.Id, 4000);
                bool exited = p.HasExited;
                bool cut = exited || after == 0;
                string detail = Fmt.Bytes(before) + " in 3 s before the block; " +
                                (exited ? "then curl stopped with exit code " + p.ExitCode : Fmt.Bytes(after) + " in the 4 s after it");
                if (cut || strong) Check(name, cut, detail);
                else Warn(name, detail + ". It stops once the app reconnects; new connections are blocked");
                return true;
            }
            finally
            {
                try { unblock(); } catch { }
                if (p != null)
                {
                    try { if (!p.HasExited) p.Kill(); } catch { }
                    p.Dispose();
                }
            }
        }

        // A UDP "conversation" that's already going (like a video call or HTTP/3): DNS queries to 1.1.1.1
        // from this process, then block this process and see whether answers stop.
        static void UdpFlowTest(string self)
        {
            if (self == null) return;
            using (var u = new UdpClient(AddressFamily.InterNetwork))
            {
                u.Client.ReceiveTimeout = 400;
                try { u.Connect(IPAddress.Parse("1.1.1.1"), 53); }
                catch (Exception e) { Info("UDP test skipped: " + e.Message); return; }

                byte[] q = { 0x12, 0x34, 0x01, 0x00, 0x00, 0x01, 0, 0, 0, 0, 0, 0,
                             7, (byte)'e', (byte)'x', (byte)'a', (byte)'m', (byte)'p', (byte)'l', (byte)'e',
                             3, (byte)'c', (byte)'o', (byte)'m', 0, 0x00, 0x01, 0x00, 0x01 };
                Func<int, int> pump = ms =>
                {
                    int got = 0;
                    var sw = Stopwatch.StartNew();
                    while (sw.ElapsedMilliseconds < ms)
                    {
                        try
                        {
                            u.Send(q, q.Length);
                            var ep = new IPEndPoint(IPAddress.Any, 0);
                            u.Receive(ref ep);
                            got++;
                        }
                        catch (SocketException)
                        {
                            Thread.Sleep(100);
                        }
                    }
                    return got;
                };

                int before = pump(2000);
                if (before == 0)
                {
                    Info("UDP test skipped: DNS to 1.1.1.1 isn't reachable here.");
                    return;
                }
                try
                {
                    Firewall.SetBlocked(self, true);
                    Thread.Sleep(800);
                    int after = pump(3000);
                    string detail = before + " answers in 2 s before the block, " + after + " in 3 s after";
                    if (after == 0) Check("Block one app: its ongoing UDP traffic stops", true, detail);
                    else Warn("Block one app: its ongoing UDP traffic stops", detail);
                }
                finally
                {
                    Firewall.SetBlocked(self, false);
                }
            }
        }

        static int Curl(out int pid)
        {
            string curl = CurlPath();
            var psi = new ProcessStartInfo(curl, "-s -o NUL --max-time 10 " + Url)
            {
                UseShellExecute = false,
                CreateNoWindow = true
            };
            using (var p = Process.Start(psi))
            {
                pid = p.Id;
                if (!p.WaitForExit(20000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        static int Curl()
        {
            int pid;
            return Curl(out pid);
        }

        static string CurlPath()
        {
            return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.System), "curl.exe");
        }

        public static int Run(string reportPath, bool trip, bool appIsRunning)
        {
            log = new StringBuilder();
            failed = passed = warnings = 0;
            log.AppendLine("NetTrain self-test, " + DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss"));
            log.AppendLine("Windows " + Environment.OSVersion.Version + ", " + (Environment.Is64BitProcess ? "64-bit" : "32-bit") +
                           ", .NET " + Environment.Version);
            log.AppendLine();

            string tmp = Path.Combine(Path.GetTempPath(), "NetTrain-selftest");
            Directory.CreateDirectory(tmp);
            Settings.FolderOverride = tmp;
            string curl = CurlPath();

            try
            {
                // 1. Firewall API
                Firewall.RuleState state = null;
                try
                {
                    state = Firewall.ReadState();
                    Check("Read Windows Firewall rules", true, state.Blocked.Count + " apps already always-blocked by NetTrain");
                }
                catch (Exception e)
                {
                    Check("Read Windows Firewall rules", false, e.Message);
                }
                string warn = Firewall.Warning();
                Check("Windows Firewall is on for the current network", warn == null, warn);

                // 2. Socket tables + process paths
                var snap = NetTables.Snapshot();
                Check("Read socket tables (which app owns which connection)", snap.Count > 0, snap.Count + " processes with sockets");
                string self = NetTables.ProcessPath(Process.GetCurrentProcess().Id);
                Check("Resolve process paths", self != null && File.Exists(self), self);

                // Embedded fonts and flags (the flyout falls back to Windows fonts if these are missing)
                var asm = typeof(SelfTest).Assembly;
                var names = asm.GetManifestResourceNames();
                int fontsIn = names.Count(n => n.StartsWith("NetTrain.Fonts."));
                Check("Fonts and flags are built into the exe", fontsIn == 4 && names.Contains("NetTrain.Assets.flags.png"),
                    fontsIn + " fonts, flags " + (names.Contains("NetTrain.Assets.flags.png") ? "present" : "missing"));

                // 3. Networks
                try
                {
                    var nets = Networks.Current();
                    Info("Networks: " + (nets.Count == 0 ? "(none found)" : string.Join(", ", nets.Select(n => n.Label).ToArray())));
                }
                catch (Exception e)
                {
                    Info("Networks: " + e.Message);
                }

                if (!File.Exists(curl))
                {
                    Check("curl.exe is available for the network tests", false, curl + " not found");
                    return Finish(reportPath);
                }

                // 4. Baseline + traffic counting
                Traffic.Start();
                Check("Start network traffic tracing (ETW)", Traffic.Running, Traffic.Error);
                Traffic.Drain();
                int curlPid;
                int baseline = Curl(out curlPid);
                Check("Baseline: curl can reach " + Url, baseline == 0, "exit code " + baseline);
                if (baseline != 0)
                {
                    Info("No internet in this environment, so the block tests below can't prove anything.");
                    return Finish(reportPath);
                }

                if (Traffic.Running)
                {
                    long down = 0, up = 0;
                    for (int i = 0; i < 10 && down == 0; i++)
                    {
                        Thread.Sleep(500);
                        long[] b;
                        if (Traffic.DrainSplit().TryGetValue(curlPid, out b)) { down += b[0]; up += b[1]; }
                    }
                    Thread.Sleep(1200);
                    long[] more;
                    if (Traffic.DrainSplit().TryGetValue(curlPid, out more)) { down += more[0]; up += more[1]; }
                    Check("Count bytes per app", down + up > 0, "saw " + Fmt.Bytes(down + up) + " for curl.exe");
                    // which servers curl talked to, and their names (the Domains view)
                    var remote = Traffic.DrainRemote().Where(kv => kv.Key.Pid == curlPid).ToList();
                    Check("See which servers an app talks to", remote.Count > 0, remote.Count + " remote address(es) for curl.exe");
                    if (!Traffic.DnsNames) Warn("Name the servers", "Windows' DNS-Client events couldn't be enabled; the Domains view will show IP addresses");
                    else if (Traffic.AnyNameContains("microsoft")) Check("Name the servers", true, "saw the www.microsoft.com lookup");
                    else Warn("Name the servers", "DNS events are on but no name for www.microsoft.com came through; the Domains view may show IP addresses");
                    Check("Count download and upload separately", down > up && up > 0,
                        "\u2193 " + Fmt.Bytes(down) + ", \u2191 " + Fmt.Bytes(up) + " (a page load downloads more than it uploads)");
                }

                // Public IP lookup (a nice-to-have, so a failure is only a warning)
                var ipInfo = PublicIp.Lookup();
                if (ipInfo != null) Check("Look up the public IP and country", true, ipInfo.Ip + " " + (ipInfo.Country ?? "(country unknown)"));
                else Warn("Look up the public IP and country", "no answer from ipify / country.is; the flyout just won't show it");

                // 5. Always-block one app
                if (state != null && state.Blocked.Contains(curl))
                {
                    Info("Skipping the per-app block test: curl.exe is already blocked by NetTrain.");
                }
                else
                {
                    try
                    {
                        Firewall.SetBlocked(curl, true);
                        int r = Curl();
                        Check("Block one app (curl.exe can't connect)", r != 0, "exit code " + r);
                    }
                    finally
                    {
                        Firewall.SetBlocked(curl, false);
                    }
                    int after = Curl();
                    Check("Unblock it again (curl.exe connects)", after == 0, "exit code " + after);

                    // Connections that are already open when the block lands
                    Action<int> block = pid =>
                    {
                        Firewall.SetBlocked(curl, true);
                        NetTables.KillTcp(new HashSet<int> { pid }); // what the app does when you block
                    };
                    Action unblock = () => Firewall.SetBlocked(curl, false);
                    OpenConnectionTest("Block one app: its open IPv4 download stops", "-4", block, unblock, true);
                    if (Run("-6 -s -o NUL --max-time 8 \"" + SmallUrl + "\"") == 0)
                        OpenConnectionTest("Block one app: its open IPv6 download stops", "-6", block, unblock, false);
                    else
                        Info("No IPv6 internet here, so the open IPv6 connection test was skipped.");
                }

                UdpFlowTest(self);

                // 6. Trip Mode
                if (trip)
                {
                    if (appIsRunning)
                    {
                        Info("Skipping the Trip Mode test because NetTrain is running. Quit it from the tray and run again.");
                    }
                    else
                    {
                        RunTripTest(curl);
                    }
                }
                else
                {
                    Info("Trip Mode test not requested (add --trip).");
                }
            }
            catch (Exception e)
            {
                Check("Unexpected error", false, e.ToString());
            }
            finally
            {
                Traffic.Stop();
            }
            return Finish(reportPath);
        }

        static void RunTripTest(string curl)
        {
            var s = new Settings();
            var cmp = StringComparer.OrdinalIgnoreCase;
            const string fakeRule = "NetTrain selftest: curl's own allow rule";
            const string fakeGroup = "NetTrain selftest";

            // Allow everything that's running right now, so the test only affects its own curl.exe.
            var allow = new HashSet<string>(cmp);
            foreach (var p in Process.GetProcesses())
            {
                string path = NetTables.ProcessPath(p.Id);
                p.Dispose();
                if (path != null && !cmp.Equals(path, curl)) allow.Add(path);
            }
            Info("Trip Mode test: allowing the " + allow.Count + " apps already running, so only curl.exe is affected.");

            var before = Firewall.Profiles.Select(x => Firewall.GetDefaultOutbound(x)).ToArray();
            var blockedApps = Firewall.NewSet();
            var blockedPkgs = Firewall.NewSet();
            bool on = false;
            Firewall.PreBlockResult pre = null;
            Action turnOn = () =>
            {
                Firewall.EnableTripMode(s, allow);
                pre = Firewall.PreBlockOwnAllowRules(allow, AppController.IsProtected, blockedApps, blockedPkgs);
                on = true;
            };

            try
            {
                // Pretend curl installed its own "allow outbound" rule, like many apps do.
                Firewall.AddForeignAllowRule(fakeRule, fakeGroup, curl);
                int r = Curl();
                Check("Setup: curl.exe with its own allow rule connects", r == 0, "exit code " + r);

                // Switch on while a download is running (the app also cuts its open connections).
                OpenConnectionTest("Trip Mode on: an open IPv4 download stops", "-4",
                    pid => { turnOn(); NetTables.KillTcp(new HashSet<int> { pid }); }, () => { }, true);
                if (!on) turnOn();

                Info("Allow-rule scan: " + pre.Scan.Apps.Count + " apps and " + pre.Scan.Packages.Count +
                     " Store apps have their own allow rules; " + pre.AddedApps + " apps and " + pre.AddedPackages + " Store apps were pre-blocked.");
                if (pre.Scan.Broad.Count > 0)
                    Warn("Rules that let any app out", pre.Scan.Broad.Count + " found, Trip Mode can't override them: " +
                         string.Join("; ", pre.Scan.Broad.Take(5).ToArray()));

                r = Curl();
                Check("Trip Mode on: an unchecked app can't connect, even with its own allow rule", r != 0, "exit code " + r);

                // Checking the app (what the checkbox does): allow rule in, explicit block out.
                Firewall.SetTripAllowed(curl, true);
                Firewall.SetTripBlocked(curl, false);
                r = Curl();
                Check("Trip Mode on: checking the app lets it connect", r == 0, "exit code " + r);
            }
            finally
            {
                Firewall.DisableTripMode(s);
                Firewall.RemoveRule(fakeRule);
            }
            var after = Firewall.Profiles.Select(x => Firewall.GetDefaultOutbound(x)).ToArray();
            Check("Trip Mode off: firewall defaults restored", before.SequenceEqual(after),
                "before " + string.Join(",", before.Select(x => x.ToString()).ToArray()) + ", after " + string.Join(",", after.Select(x => x.ToString()).ToArray()));
            int last = Curl();
            Check("Trip Mode off: curl.exe connects again", last == 0, "exit code " + last);
        }

        static int Finish(string reportPath)
        {
            log.AppendLine();
            log.AppendLine(failed == 0 ? "All " + passed + " checks passed." : failed + " of " + (passed + failed) + " checks failed.");
            if (warnings > 0) log.AppendLine(warnings + " warning(s): known weak spots, see WARN lines above.");
            try
            {
                File.WriteAllText(reportPath, log.ToString());
            }
            catch
            {
            }
            return failed == 0 ? 0 : 1;
        }
    }
}
