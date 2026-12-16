// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using Microsoft.Win32;

namespace NetTrain
{
    // Windows 11 keeps a registry entry per tray icon with an IsPromoted flag; that's the same switch as
    // Settings > Personalization > Taskbar > Other system tray icons. Setting it keeps the icon on the
    // taskbar instead of the ^ overflow. The entry only appears after the icon has been shown once.
    static class TrayPromote
    {
        const string Root = @"Control Panel\NotifyIconSettings";

        public static bool Supported
        {
            get
            {
                try
                {
                    using (var k = Registry.CurrentUser.OpenSubKey(Root)) return k != null;
                }
                catch
                {
                    return false;
                }
            }
        }

        // Returns how many NetTrain entries were found (0 if Windows hasn't created one yet).
        public static int Apply(bool visible)
        {
            int found = 0;
            try
            {
                using (var root = Registry.CurrentUser.OpenSubKey(Root, true))
                {
                    if (root == null) return 0;
                    foreach (string name in root.GetSubKeyNames())
                    {
                        using (var k = root.OpenSubKey(name, true))
                        {
                            if (k == null) continue;
                            string path = k.GetValue("ExecutablePath") as string;
                            if (path == null || !path.EndsWith(@"\NetTrain.exe", StringComparison.OrdinalIgnoreCase)) continue;
                            found++;
                            object cur = k.GetValue("IsPromoted");
                            int want = visible ? 1 : 0;
                            if (!(cur is int) || (int)cur != want) k.SetValue("IsPromoted", want, RegistryValueKind.DWord);
                        }
                    }
                }
            }
            catch
            {
            }
            return found;
        }
    }
}
