// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Diagnostics;
using System.Diagnostics.Eventing.Reader;
using System.Runtime.InteropServices;

namespace NetTrain
{
    // Notices when a blocked app tries to connect, so the tray icon can flash (like TripMode).
    // Windows only reports blocked connections (Security event 5157) when failure auditing is on for
    // "Filtering Platform Connection". NetTrain turns that on only while the switch is on, and only if
    // it was off, and turns it back off afterwards. --reset and uninstall restore it too.
    // While it's on, Windows writes blocked attempts to the Security event log.
    static class BlockWatch
    {
        const string Subcategory = "{0CCE9226-69AE-11D9-BED3-505054503030}"; // Filtering Platform Connection
        const string Outbound = "%%14593";

        [DllImport("advapi32.dll", SetLastError = true)]
        static extern bool AuditQuerySystemPolicy([In] Guid[] subCategoryGuids, uint count, out IntPtr policy);

        [DllImport("advapi32.dll")]
        static extern void AuditFree(IntPtr buffer);

        static readonly object sync = new object();
        static EventLogWatcher watcher;

        // true/false = failure auditing is on/off; null = couldn't tell
        static bool? FailureAuditOn()
        {
            try
            {
                IntPtr p;
                if (!AuditQuerySystemPolicy(new[] { new Guid(Subcategory) }, 1, out p)) return null;
                try { return (Marshal.ReadInt32(p, 16) & 2) != 0; } // AUDIT_POLICY_INFORMATION.AuditingInformation
                finally { AuditFree(p); }
            }
            catch
            {
                return null;
            }
        }

        static int Auditpol(string args)
        {
            var psi = new ProcessStartInfo("auditpol.exe", args) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                if (!p.WaitForExit(10000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        // Turns failure auditing on if it's off, and remembers that we did.
        public static void EnableAudit(Settings s)
        {
            if (FailureAuditOn() == true) return; // already on (yours or a policy's): leave it alone
            if (Auditpol("/set /subcategory:" + Subcategory + " /failure:enable") == 0)
            {
                s.AuditChanged = true;
                s.Save();
            }
        }

        // Puts failure auditing back the way it was, if NetTrain changed it.
        public static void RestoreAudit(Settings s)
        {
            if (!s.AuditChanged) return;
            try { Auditpol("/set /subcategory:" + Subcategory + " /failure:disable"); } catch { }
            s.AuditChanged = false;
            s.Save();
        }

        public static void Start(Action<int> blockedPid)
        {
            lock (sync)
            {
                if (watcher != null) return;
                var q = new EventLogQuery("Security", PathType.LogName, "*[System[(EventID=5157)]]");
                watcher = new EventLogWatcher(q);
                watcher.EventRecordWritten += (sender, e) =>
                {
                    var r = e.EventRecord;
                    if (r == null) return;
                    try
                    {
                        // 5157 data: ProcessID, Application, Direction, SourceAddress, ...
                        var props = r.Properties;
                        if (props.Count < 3) return;
                        if (!Outbound.Equals(props[2].Value as string)) return;
                        blockedPid(Convert.ToInt32(props[0].Value));
                    }
                    catch
                    {
                    }
                    finally
                    {
                        r.Dispose();
                    }
                };
                watcher.Enabled = true;
            }
        }

        public static void Stop()
        {
            lock (sync)
            {
                if (watcher == null) return;
                try { watcher.Enabled = false; watcher.Dispose(); } catch { }
                watcher = null;
            }
        }
    }
}
