// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Runtime.InteropServices;

namespace NetTrain
{
    // Maps a Store app's exe path to its package SID, which is how Windows Firewall identifies Store apps.
    static class Packages
    {
        [DllImport("userenv.dll", CharSet = CharSet.Unicode)]
        static extern int DeriveAppContainerSidFromAppContainerName(string name, out IntPtr sid);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
        static extern bool ConvertSidToStringSid(IntPtr sid, out IntPtr text);

        [DllImport("advapi32.dll")]
        static extern IntPtr FreeSid(IntPtr sid);

        [DllImport("kernel32.dll")]
        static extern IntPtr LocalFree(IntPtr mem);

        // C:\Program Files\WindowsApps\<Name>_<Version>_<Arch>_<ResourceId>_<PublisherId>\app.exe
        //   -> package family name "<Name>_<PublisherId>" -> AppContainer SID
        public static string SidForPath(string path)
        {
            try
            {
                const string marker = @"\WindowsApps\";
                int i = path.IndexOf(marker, StringComparison.OrdinalIgnoreCase);
                if (i < 0) return null;
                string rest = path.Substring(i + marker.Length);
                int slash = rest.IndexOf('\\');
                if (slash <= 0) return null;
                string[] parts = rest.Substring(0, slash).Split('_');
                if (parts.Length < 5) return null;
                string family = (parts[0] + "_" + parts[parts.Length - 1]).ToLowerInvariant();

                IntPtr sid;
                if (DeriveAppContainerSidFromAppContainerName(family, out sid) != 0) return null;
                try
                {
                    IntPtr text;
                    if (!ConvertSidToStringSid(sid, out text)) return null;
                    try { return Marshal.PtrToStringUni(text); }
                    finally { LocalFree(text); }
                }
                finally
                {
                    FreeSid(sid);
                }
            }
            catch
            {
                return null;
            }
        }
    }
}
