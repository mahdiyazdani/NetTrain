// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Text;

namespace NetTrain
{
    // Reads which processes own which sockets (like `netstat -ano`) and can cut live TCP connections.
    static class NetTables
    {
        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll")]
        static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

        [DllImport("iphlpapi.dll")]
        static extern int SetTcpEntry(ref MIB_TCPROW row);

        [DllImport("kernel32.dll", SetLastError = true)]
        static extern IntPtr OpenProcess(int access, bool inherit, int pid);

        [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
        static extern bool QueryFullProcessImageName(IntPtr process, int flags, StringBuilder name, ref int size);

        [DllImport("kernel32.dll")]
        static extern bool CloseHandle(IntPtr handle);

        [StructLayout(LayoutKind.Sequential)]
        struct MIB_TCPROW
        {
            public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort;
        }

        const int AF_INET = 2, AF_INET6 = 23;
        const int TCP_TABLE_OWNER_PID_ALL = 5, UDP_TABLE_OWNER_PID = 1;
        const int ERROR_INSUFFICIENT_BUFFER = 122;
        const int TCP_CLOSED = 1, TCP_LISTEN = 2, TCP_TIME_WAIT = 11, TCP_DELETE_TCB = 12;
        const int PROCESS_QUERY_LIMITED_INFORMATION = 0x1000;

        public class PidStats
        {
            public int Tcp;    // active TCP connections
            public int Listen; // listening TCP sockets
            public int Udp;    // UDP sockets
        }

        static void ReadTable(bool tcp, int af, Action<IntPtr> onRow)
        {
            int rowSize = tcp ? (af == AF_INET ? 24 : 56) : (af == AF_INET ? 12 : 28);
            int tableClass = tcp ? TCP_TABLE_OWNER_PID_ALL : UDP_TABLE_OWNER_PID;
            int size = 0;
            if (tcp) GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, tableClass, 0);
            else GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, tableClass, 0);

            for (int attempt = 0; attempt < 4; attempt++)
            {
                size += 4096; // room for sockets opened between the two calls
                IntPtr buf = Marshal.AllocHGlobal(size);
                try
                {
                    uint r = tcp
                        ? GetExtendedTcpTable(buf, ref size, false, af, tableClass, 0)
                        : GetExtendedUdpTable(buf, ref size, false, af, tableClass, 0);
                    if (r == ERROR_INSUFFICIENT_BUFFER) continue;
                    if (r != 0) return;
                    int count = Marshal.ReadInt32(buf);
                    for (int i = 0; i < count; i++) onRow(IntPtr.Add(buf, 4 + i * rowSize));
                    return;
                }
                finally
                {
                    Marshal.FreeHGlobal(buf);
                }
            }
        }

        public static Dictionary<int, PidStats> Snapshot()
        {
            var d = new Dictionary<int, PidStats>();
            Func<int, PidStats> get = pid =>
            {
                PidStats s;
                if (!d.TryGetValue(pid, out s)) { s = new PidStats(); d[pid] = s; }
                return s;
            };

            // Row layouts: MIB_TCPROW_OWNER_PID (state@0, pid@20), MIB_TCP6ROW_OWNER_PID (state@48, pid@52),
            // MIB_UDPROW_OWNER_PID (pid@8), MIB_UDP6ROW_OWNER_PID (pid@24).
            ReadTable(true, AF_INET, p => CountTcp(get(Marshal.ReadInt32(p, 20)), Marshal.ReadInt32(p, 0)));
            ReadTable(true, AF_INET6, p => CountTcp(get(Marshal.ReadInt32(p, 52)), Marshal.ReadInt32(p, 48)));
            ReadTable(false, AF_INET, p => get(Marshal.ReadInt32(p, 8)).Udp++);
            ReadTable(false, AF_INET6, p => get(Marshal.ReadInt32(p, 24)).Udp++);
            return d;
        }

        static void CountTcp(PidStats s, int state)
        {
            if (state == TCP_LISTEN) s.Listen++;
            else if (state != TCP_TIME_WAIT && state != TCP_CLOSED) s.Tcp++;
        }

        // Cuts open IPv4 TCP connections owned by these processes so a new block applies right away
        // (the firewall only checks new connections). Loopback connections are left alone because
        // apps use them for local IPC, and the firewall doesn't filter loopback anyway.
        // Windows has no equivalent call for IPv6; those connections end when the app reconnects.
        public static int KillTcp(HashSet<int> pids)
        {
            if (pids.Count == 0) return 0;
            var rows = new List<MIB_TCPROW>();
            ReadTable(true, AF_INET, p =>
            {
                int state = Marshal.ReadInt32(p, 0);
                int pid = Marshal.ReadInt32(p, 20);
                uint remote = (uint)Marshal.ReadInt32(p, 12);
                bool loopback = (remote & 0xFF) == 127 || remote == 0;
                if (!pids.Contains(pid) || loopback) return;
                if (state == TCP_LISTEN || state == TCP_TIME_WAIT || state == TCP_CLOSED) return;
                rows.Add(new MIB_TCPROW
                {
                    State = TCP_DELETE_TCB,
                    LocalAddr = (uint)Marshal.ReadInt32(p, 4),
                    LocalPort = (uint)Marshal.ReadInt32(p, 8),
                    RemoteAddr = remote,
                    RemotePort = (uint)Marshal.ReadInt32(p, 16)
                });
            });

            int killed = 0;
            foreach (var row in rows)
            {
                var r = row;
                if (SetTcpEntry(ref r) == 0) killed++;
            }
            return killed;
        }

        public static string ProcessPath(int pid)
        {
            if (pid == 0 || pid == 4) return null; // Idle, System
            IntPtr h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) return null;
            try
            {
                var sb = new StringBuilder(1024);
                int size = sb.Capacity;
                return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString() : null;
            }
            finally
            {
                CloseHandle(h);
            }
        }
    }
}
