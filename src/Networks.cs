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
            public bool IsWifi;
            public string Ssid;
        }

        // Network List Manager gives the same names Windows shows in the network flyout
        // (the SSID for Wi-Fi) without needing location permission like `netsh wlan` does.
        static readonly Guid NetworkListManager = new Guid("DCB00C01-570F-4A9B-8D69-199FDBA5723B");
        const int NLM_ENUM_NETWORK_CONNECTED = 1;

        public static List<Info> Current()
        {
            var list = new List<Info>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var c in Connections())
                if (c.Info != null && seen.Add(c.Info.Key)) list.Add(c.Info);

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

        // ---------- naming: Wi-Fi networks go by their real name (SSID) ----------
        // Windows' own network names get a number added when it sees the same Wi-Fi a little differently
        // ("ID97" becomes "ID97 2", then "ID97 3"), which would split usage into separate networks.

        class Conn
        {
            public string AdapterId;
            public bool Internet;
            public Info Info;
        }

        static List<Conn> Connections()
        {
            var result = new List<Conn>();
            Dictionary<string, NetworkInterface> adapters = new Dictionary<string, NetworkInterface>(StringComparer.OrdinalIgnoreCase);
            try { foreach (var ni in NetworkInterface.GetAllNetworkInterfaces()) adapters[ni.Id] = ni; } catch { }
            var ssids = WlanSsids();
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
                        string adapter = AdapterId(c);
                        NetworkInterface ni = null;
                        if (adapter != null) adapters.TryGetValue(adapter, out ni);
                        bool wifi = ni != null && ni.NetworkInterfaceType == NetworkInterfaceType.Wireless80211;
                        string ssid = null;
                        if (wifi && adapter != null) ssids.TryGetValue(adapter, out ssid);
                        if (wifi && string.IsNullOrEmpty(ssid)) ssid = StripNumber(name);
                        string label = wifi ? ssid : name;
                        bool internet = c.IsConnectedToInternet;
                        result.Add(new Conn
                        {
                            AdapterId = adapter,
                            Internet = internet,
                            Info = new Info { Key = "net:" + label, Label = label, IsWifi = wifi, Ssid = wifi ? ssid : null }
                        });
                    }
                    catch
                    {
                    }
                }
            }
            catch
            {
            }
            return result;
        }

        // "ID97 3" -> "ID97" (only used for Wi-Fi when Windows won't tell us the SSID)
        public static string StripNumber(string name)
        {
            var m = System.Text.RegularExpressions.Regex.Match(name ?? "", @"^(.*\S)\s+\d+$");
            return m.Success ? m.Groups[1].Value : name;
        }

        [System.Runtime.InteropServices.DllImport("wlanapi.dll")]
        static extern int WlanOpenHandle(int clientVersion, IntPtr reserved, out int negotiated, out IntPtr handle);
        [System.Runtime.InteropServices.DllImport("wlanapi.dll")]
        static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
        [System.Runtime.InteropServices.DllImport("wlanapi.dll")]
        static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
        [System.Runtime.InteropServices.DllImport("wlanapi.dll")]
        static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opCode, IntPtr reserved, out int size, out IntPtr data, IntPtr valueType);
        [System.Runtime.InteropServices.DllImport("wlanapi.dll")]
        static extern void WlanFreeMemory(IntPtr memory);

        // adapter GUID ("{...}") -> SSID of the Wi-Fi it's connected to. Empty if Windows won't say
        // (Windows 11 may require location access for this) or there's no Wi-Fi.
        static Dictionary<string, string> WlanSsids()
        {
            var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            IntPtr handle = IntPtr.Zero, list = IntPtr.Zero;
            try
            {
                int negotiated;
                if (WlanOpenHandle(2, IntPtr.Zero, out negotiated, out handle) != 0) return result;
                if (WlanEnumInterfaces(handle, IntPtr.Zero, out list) != 0) return result;
                int count = System.Runtime.InteropServices.Marshal.ReadInt32(list, 0);
                for (int i = 0; i < count; i++)
                {
                    IntPtr item = IntPtr.Add(list, 8 + i * 532); // WLAN_INTERFACE_INFO
                    var bytes = new byte[16];
                    System.Runtime.InteropServices.Marshal.Copy(item, bytes, 0, 16);
                    var guid = new Guid(bytes);
                    int size;
                    IntPtr data;
                    if (WlanQueryInterface(handle, ref guid, 7 /* current_connection */, IntPtr.Zero, out size, out data, IntPtr.Zero) != 0) continue;
                    try
                    {
                        // WLAN_CONNECTION_ATTRIBUTES: profile name @8 (WCHAR[256]), DOT11_SSID @520 (length, 32 bytes)
                        int len = System.Runtime.InteropServices.Marshal.ReadInt32(data, 520);
                        string ssid = null;
                        if (len > 0 && len <= 32)
                        {
                            var raw = new byte[len];
                            System.Runtime.InteropServices.Marshal.Copy(IntPtr.Add(data, 524), raw, 0, len);
                            ssid = System.Text.Encoding.UTF8.GetString(raw);
                        }
                        if (string.IsNullOrEmpty(ssid)) ssid = System.Runtime.InteropServices.Marshal.PtrToStringUni(IntPtr.Add(data, 8));
                        if (!string.IsNullOrEmpty(ssid)) result[guid.ToString("B")] = ssid;
                    }
                    finally
                    {
                        WlanFreeMemory(data);
                    }
                }
            }
            catch
            {
            }
            finally
            {
                if (list != IntPtr.Zero) try { WlanFreeMemory(list); } catch { }
                if (handle != IntPtr.Zero) try { WlanCloseHandle(handle, IntPtr.Zero); } catch { }
            }
            return result;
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

            // Match the adapter to its network (Wi-Fi by SSID, see Connections()).
            Conn match = null, firstInternet = null, first = null;
            foreach (var c in Connections())
            {
                if (first == null) first = c;
                if (c.Internet && firstInternet == null) firstInternet = c;
                if (best != null && c.AdapterId != null && string.Equals(c.AdapterId, best.Id, StringComparison.OrdinalIgnoreCase)) match = c;
            }
            var pick = match ?? firstInternet ?? first;
            if (pick != null) return pick.Info;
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
