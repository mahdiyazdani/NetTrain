// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Net.NetworkInformation;

namespace NetTrain
{
    // Figures out which networks the PC is on, so Trip Mode can switch on by itself
    // (e.g. on your phone's hotspot) like TripMode does on the Mac.
    static class Networks
    {
        public class Info
        {
            public string Key;
            public string Label;
            public bool IsTether;
        }

        // Network List Manager gives the same names Windows shows in the network flyout
        // (the SSID for Wi-Fi) without needing location permission like `netsh wlan` does.
        static readonly Guid NetworkListManager = new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
        const int NLM_ENUM_NETWORK_CONNECTED = 1;

        public static List<Info> Current()
        {
            var list = new List<Info>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            try
            {
                dynamic nlm = Activator.CreateInstance(Type.GetTypeFromCLSID(NetworkListManager));
                object nets = nlm.GetNetworks(NLM_ENUM_NETWORK_CONNECTED);
                foreach (dynamic net in ComUtil.Enumerate(nets))
                {
                    string name = net.GetName();
                    if (!string.IsNullOrEmpty(name) && seen.Add("net:" + name))
                        list.Add(new Info { Key = "net:" + name, Label = name });
                }
            }
            catch
            {
                // NLM unavailable: we just won't offer per-network auto-switching.
            }

            try
            {
                foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != OperationalStatus.Up) continue;
                    string desc = ni.Description ?? "";
                    if (IsTetherAdapter(desc) && seen.Add("tether:" + desc))
                        list.Add(new Info { Key = "tether:" + desc, Label = desc + " (phone tethering)", IsTether = true });
                }
            }
            catch
            {
            }

            return list;
        }

        [System.Runtime.InteropServices.DllImport("iphlpapi.dll")]
        static extern int GetBestInterface(uint destAddr, out uint bestIfIndex);

        // The network your internet traffic goes over right now: the adapter Windows would use to reach
        // the internet (GetBestInterface), named the way Windows names it (Wi-Fi name / SSID).
        // Usage is counted against this. Returns null when there's no network at all.
        public static Info Primary()
        {
            NetworkInterface best = null;
            try
            {
                uint idx;
                if (GetBestInterface(0x01010101 /* 1.1.1.1 */, out idx) == 0)
                {
                    foreach (var ni in NetworkInterface.GetAllNetworkInterfaces())
                    {
                        try
                        {
                            var v4 = ni.GetIPProperties().GetIPv4Properties();
                            if (v4 != null && v4.Index == idx) { best = ni; break; }
                        }
                        catch
                        {
                        }
                    }
                }
            }
            catch
            {
            }

            if (best != null && IsTetherAdapter(best.Description ?? ""))
                return new Info { Key = "tether:" + best.Description, Label = "USB tethering", IsTether = true };

            // Match the adapter to its Network List Manager network to get the name Windows shows.
            string firstInternet = null, first = null, match = null;
            try
            {
                dynamic nlm = Activator.CreateInstance(Type.GetTypeFromCLSID(NetworkListManager));
                object conns = nlm.GetNetworkConnections();
                foreach (dynamic c in ComUtil.Enumerate(conns))
                {
                    try
                    {
                        bool connected = c.IsConnected;
                        if (!connected) continue;
                        string name = c.GetNetwork().GetName();
                        if (string.IsNullOrEmpty(name)) continue;
                        if (first == null) first = name;
                        bool internet = c.IsConnectedToInternet;
                        if (internet && firstInternet == null) firstInternet = name;
                        string adapter = AdapterId(c);
                        if (best != null && adapter != null && string.Equals(adapter, best.Id, StringComparison.OrdinalIgnoreCase)) match = name;
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }

            string pick = match ?? firstInternet ?? first;
            if (pick != null) return new Info { Key = "net:" + pick, Label = pick };
            if (best != null) return new Info { Key = "adapter:" + best.Description, Label = best.Name };
            return null;
        }

        static string AdapterId(dynamic connection)
        {
            try
            {
                object g = connection.GetAdapterId();
                if (g is Guid) return ((Guid)g).ToString("B");
                var s = g as string;
                if (s != null) return Guid.Parse(s).ToString("B");
            }
            catch
            {
            }
            return null;
        }

        static bool IsTetherAdapter(string desc)
        {
            string[] markers = { "Apple Mobile Device Ethernet", "Remote NDIS", "RNDIS" };
            foreach (string m in markers)
                if (desc.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
