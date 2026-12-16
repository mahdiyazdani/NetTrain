// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Diagnostics;
using System.IO;
using System.Security;
using System.Security.Principal;
using System.Text;

namespace NetTrain
{
    // "Start with Windows": a Task Scheduler task that runs NetTrain --tray at sign-in with highest
    // privileges, so there's no UAC prompt every time you sign in.
    static class Startup
    {
        const string TaskName = "NetTrain";

        static int Schtasks(string args)
        {
            var psi = new ProcessStartInfo("schtasks.exe", args)
            {
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };
            using (var p = Process.Start(psi))
            {
                p.StandardOutput.ReadToEnd();
                p.StandardError.ReadToEnd();
                if (!p.WaitForExit(15000)) { try { p.Kill(); } catch { } return -1; }
                return p.ExitCode;
            }
        }

        public static bool IsEnabled()
        {
            try { return Schtasks("/Query /TN \"" + TaskName + "\"") == 0; }
            catch { return false; }
        }

        public static void Enable(string exe)
        {
            string user = SecurityElement.Escape(WindowsIdentity.GetCurrent().Name);
            string xml =
                "<?xml version=\"1.0\" encoding=\"UTF-16\"?>\r\n" +
                "<Task version=\"1.2\" xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\">\r\n" +
                "  <RegistrationInfo><Description>Starts NetTrain in the tray at sign-in</Description></RegistrationInfo>\r\n" +
                "  <Triggers><LogonTrigger><Enabled>true</Enabled><UserId>" + user + "</UserId></LogonTrigger></Triggers>\r\n" +
                "  <Principals><Principal id=\"Author\"><UserId>" + user + "</UserId><LogonType>InteractiveToken</LogonType><RunLevel>HighestAvailable</RunLevel></Principal></Principals>\r\n" +
                "  <Settings>\r\n" +
                "    <MultipleInstancesPolicy>IgnoreNew</MultipleInstancesPolicy>\r\n" +
                "    <DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>\r\n" +
                "    <StopIfGoingOnBatteries>false</StopIfGoingOnBatteries>\r\n" +
                "    <ExecutionTimeLimit>PT0S</ExecutionTimeLimit>\r\n" +
                "    <Enabled>true</Enabled>\r\n" +
                "  </Settings>\r\n" +
                "  <Actions Context=\"Author\"><Exec><Command>" + SecurityElement.Escape(exe) + "</Command><Arguments>--tray</Arguments></Exec></Actions>\r\n" +
                "</Task>\r\n";
            string file = Path.Combine(Path.GetTempPath(), "NetTrain-task.xml");
            File.WriteAllText(file, xml, Encoding.Unicode);
            try
            {
                int r = Schtasks("/Create /TN \"" + TaskName + "\" /XML \"" + file + "\" /F");
                if (r != 0) throw new Exception("Task Scheduler refused the startup task (schtasks exit code " + r + ").");
            }
            finally
            {
                try { File.Delete(file); } catch { }
            }
        }

        public static void Disable()
        {
            if (IsEnabled()) Schtasks("/Delete /TN \"" + TaskName + "\" /F");
        }
    }
}
