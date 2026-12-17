// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.IO;
using System.Xml.Serialization;

namespace NetTrain
{
    public class SavedAction
    {
        public int Profile;
        public int Action;
    }

    // A data cap for one network, e.g. 10 GB a month on "My Hotspot".
    public class DataLimit
    {
        public string Network;
        public long Bytes;
        public bool Daily; // per day instead of per month
    }

    // A network that has its own list of checked apps.
    public class NetworkApps
    {
        public string Network;
        public List<string> Apps = new List<string>();
    }

    // Stored in C:\ProgramData\NetTrain\settings.xml
    public class Settings
    {
        public bool TripMode;
        public bool AutoTripActive;          // Trip Mode was switched on by a remembered network
        public bool AutoTether = true;       // turn Trip Mode on when tethering to a phone over USB
        public bool ShowOnlyNetworkApps = true;
        public Period Period = Period.Session;
        public string UsageNetwork = "";            // meter shows: "" = current network, "*" = all networks, or a network key   // last period picked (Live monitor, This session, Today, This month)
        public bool Notifications = true;        // Windows notification when it turns on or off
        public bool AuditChanged;                // NetTrain turned on firewall failure auditing (to put it back later)
        public bool FlashBlocked = true;         // flash the tray icon when a blocked app tries to connect (switch on only)
        public bool ShowPublicIp = true;         // look up and show the public IP and country
        public bool NotifyIpChange = true;       // notification when the public IP changes
        public bool KeepIconVisible = true;      // keep the tray icon out of the ^ overflow (Windows 11)
        public List<string> TripAllow = new List<string>();     // apps allowed while Trip Mode is on
        public List<NetworkApps> NetworkAllow = new List<NetworkApps>(); // networks with their own checked apps
        public List<DataLimit> Limits = new List<DataLimit>();
        public List<string> LimitAlerts = new List<string>();     // "network|period|80" alerts already shown
        public List<string> ExtraApps = new List<string>();     // apps added by hand
        public List<string> Hidden = new List<string>();        // forgotten apps, hidden until they use the network again
        public List<string> TripNetworks = new List<string>();  // networks that turn Trip Mode on
        public List<SavedAction> SavedOutbound = new List<SavedAction>(); // firewall defaults before Trip Mode

        public static string FolderOverride; // used by --selftest so it never touches your real settings

        public static string Folder
        {
            get
            {
                if (FolderOverride != null) return FolderOverride;
                return Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "NetTrain");
            }
        }

        static string FilePath
        {
            get { return Path.Combine(Folder, "settings.xml"); }
        }

        public static Settings Load()
        {
            try
            {
                if (File.Exists(FilePath))
                {
                    using (var f = File.OpenRead(FilePath))
                    {
                        var s = (Settings)new XmlSerializer(typeof(Settings)).Deserialize(f);
                        if (s != null) return s;
                    }
                }
            }
            catch
            {
                // Corrupt or unreadable file: start fresh rather than refusing to run.
            }
            return new Settings();
        }

        public void Save()
        {
            Directory.CreateDirectory(Folder);
            string tmp = FilePath + ".tmp";
            using (var f = File.Create(tmp))
            {
                new XmlSerializer(typeof(Settings)).Serialize(f, this);
            }
            if (File.Exists(FilePath)) File.Delete(FilePath);
            File.Move(tmp, FilePath);
        }
    }
}
