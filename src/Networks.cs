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

        static bool IsTetherAdapter(string desc)
        {
            string[] markers = { "Apple Mobile Device Ethernet", "Remote NDIS", "RNDIS" };
            foreach (string m in markers)
                if (desc.IndexOf(m, StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return false;
        }
    }
}
