// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Threading;
using System.Windows.Forms;

[assembly: System.Reflection.AssemblyTitle("NetTrain")]
[assembly: System.Reflection.AssemblyProduct("NetTrain")]
[assembly: System.Reflection.AssemblyDescription("Per-app internet switch for Windows")]
[assembly: System.Reflection.AssemblyCompany("Mahdi Yazdani")]
[assembly: System.Reflection.AssemblyCopyright("Copyright (C) 2026 Mahdi Yazdani. Licensed under GPL-3.0-or-later.")]
[assembly: System.Reflection.AssemblyVersion("1.0.0.0")]
[assembly: System.Reflection.AssemblyFileVersion("1.0.0.0")]

namespace NetTrain
{
    static class Program
    {
        [DllImport("user32.dll")]
        static extern bool SetProcessDPIAware();

        // Usage:
        //   NetTrain.exe            open the app (shows the flyout)
        //   NetTrain.exe --tray     start in the tray without showing the flyout (used at sign-in)
        //   NetTrain.exe --reset    restore normal internet access and remove all NetTrain firewall rules
        //   NetTrain.exe --reset --quiet   same, without a message (used by the uninstaller)
        //   NetTrain.exe --selftest [--trip] [--report file]   run the checks in SelfTest.cs
        //   NetTrain.exe --startup on|off   turn "Start with Windows" on or off (used by the installer)
        //   NetTrain.exe --quit             ask a running copy to quit quietly (used by the installer)
        [STAThread]
        static int Main(string[] args)
        {
            bool tray = args.Contains("--tray");
            bool reset = args.Contains("--reset");
            bool quiet = args.Contains("--quiet");
            bool selftest = args.Contains("--selftest");
            int si = Array.IndexOf(args, "--startup");
            string startupArg = si >= 0 && si + 1 < args.Length ? args[si + 1].ToLowerInvariant() : null;

            // Ask a running copy to quit (the installer does this before replacing the exe). No admin needed.
            if (args.Contains("--quit"))
            {
                try
                {
                    using (var ev = EventWaitHandle.OpenExisting(QuitEventName, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize))
                        ev.Set();
                }
                catch
                {
                }
                return 0;
            }

            try { SetProcessDPIAware(); } catch { }
            // TLS 1.2 for the public IP lookup (older .NET defaults don't include it)
            try { System.Net.ServicePointManager.SecurityProtocol |= (System.Net.SecurityProtocolType)3072; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);

            // If NetTrain is already running, ask it to show the flyout. This works without admin
            // rights, so opening it from the Start menu doesn't trigger a UAC prompt.
            if (!reset && !selftest && startupArg == null && SignalRunningCopy()) return 0;

            if (!IsAdmin())
            {
                // Changing firewall rules and reading network events both need admin rights.
                try
                {
                    Process.Start(new ProcessStartInfo(Application.ExecutablePath, string.Join(" ", args))
                    {
                        UseShellExecute = true,
                        Verb = "runas"
                    });
                }
                catch (Win32Exception)
                {
                    if (!quiet)
                        MessageBox.Show("NetTrain needs administrator rights to change Windows Firewall rules.",
                            "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Information);
                }
                return 0;
            }

            if (reset) return Reset(quiet);
            if (startupArg != null)
            {
                try
                {
                    if (startupArg == "on") Startup.Enable(Application.ExecutablePath);
                    else Startup.Disable();
                    return 0;
                }
                catch (Exception e)
                {
                    if (!quiet) MessageBox.Show(e.Message, "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                    return 1;
                }
            }
            if (selftest)
            {
                int i = Array.IndexOf(args, "--report");
                string report = i >= 0 && i + 1 < args.Length ? args[i + 1] : "NetTrain-selftest.txt";
                bool appRunning;
                try
                {
                    Mutex running;
                    appRunning = Mutex.TryOpenExisting(@"Local\NetTrain.Instance", out running);
                    if (running != null) running.Dispose();
                }
                catch
                {
                    appRunning = true; // exists but we can't open it
                }
                return SelfTest.Run(report, args.Contains("--trip"), appRunning);
            }

            bool created;
            using (var mutex = new Mutex(true, @"Local\NetTrain.Instance", out created))
            {
                if (!created)
                {
                    SignalRunningCopy();
                    return 0;
                }

                // Let the signed-in user's non-elevated processes signal us (see SignalRunningCopy).
                var security = new EventWaitHandleSecurity();
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    new SecurityIdentifier(WellKnownSidType.AuthenticatedUserSid, null),
                    EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize, AccessControlType.Allow));
                security.AddAccessRule(new EventWaitHandleAccessRule(
                    new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                    EventWaitHandleRights.FullControl, AccessControlType.Allow));

                bool created2;
                using (var show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowEventName, out created2, security))
                using (var quit = new EventWaitHandle(false, EventResetMode.AutoReset, QuitEventName, out created2, security))
                {
                    // A tray app shouldn't throw a .NET crash dialog at you: log unexpected errors and keep going.
                    Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
                    Application.ThreadException += (s, e) => LogError(e.Exception);
                    AppDomain.CurrentDomain.UnhandledException += (s, e) => LogError(e.ExceptionObject as Exception);
                    Application.Run(new TrayContext(tray, show, quit));
                }
                GC.KeepAlive(mutex);
            }
            return 0;
        }

        const string ShowEventName = @"Local\NetTrain.Show";
        const string QuitEventName = @"Local\NetTrain.Quit";

        static bool SignalRunningCopy()
        {
            try
            {
                using (var ev = EventWaitHandle.OpenExisting(ShowEventName, EventWaitHandleRights.Modify | EventWaitHandleRights.Synchronize))
                    ev.Set();
                return true;
            }
            catch
            {
                return false;
            }
        }

        // C:\ProgramData\NetTrain\errors.log, kept to the last ~200 KB
        public static void LogError(Exception e)
        {
            if (e == null) return;
            try
            {
                System.IO.Directory.CreateDirectory(Settings.Folder);
                string path = System.IO.Path.Combine(Settings.Folder, "errors.log");
                if (System.IO.File.Exists(path) && new System.IO.FileInfo(path).Length > 200 * 1024)
                    System.IO.File.Delete(path);
                System.IO.File.AppendAllText(path, DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss") + "  " +
                    System.Reflection.Assembly.GetExecutingAssembly().GetName().Version + "\r\n" + e + "\r\n\r\n");
            }
            catch
            {
            }
        }

        static bool IsAdmin()
        {
            using (var id = WindowsIdentity.GetCurrent())
                return new WindowsPrincipal(id).IsInRole(WindowsBuiltInRole.Administrator);
        }

        static int Reset(bool quiet)
        {
            var s = Settings.Load();
            try
            {
                Firewall.ResetAll(s);
                BlockWatch.RestoreAudit(s);
                s.TripMode = false;
                s.AutoTripActive = false;
                s.Save();
                if (!quiet)
                    MessageBox.Show("Done. NetTrain's firewall rules are gone and every app can use the internet again.",
                        "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Information);
                return 0;
            }
            catch (Exception e)
            {
                if (!quiet)
                    MessageBox.Show("Reset failed:\n\n" + e.Message, "NetTrain", MessageBoxButtons.OK, MessageBoxIcon.Warning);
                return 1;
            }
        }
    }
}
