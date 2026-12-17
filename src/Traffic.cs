// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Linq;
using System.Threading;

namespace NetTrain
{
    // Per-process byte counting using the kernel TCP/IP and UDP event tracing (ETW) that ships with
    // Windows. Runs a private "system logger" session (Windows 8+), so it doesn't clash with other
    // tools that use the classic NT Kernel Logger. No driver needed, but it needs admin rights.
    // Structure offsets below are for 64-bit Windows (x64 and ARM64); on 32-bit Windows usage is off.
    static class Traffic
    {
        const string SessionName = "NetTrain-Traffic";

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "StartTraceW")]
        static extern int StartTrace(out ulong handle, string name, IntPtr properties);

        [DllImport("advapi32.dll", CharSet = CharSet.Unicode, EntryPoint = "ControlTraceW")]
        static extern int ControlTrace(ulong handle, string name, IntPtr properties, uint code);

        [DllImport("advapi32.dll", EntryPoint = "OpenTraceW", SetLastError = true)]
        static extern ulong OpenTrace(IntPtr logfile);

        [DllImport("advapi32.dll")]
        static extern int ProcessTrace(ulong[] handles, uint count, IntPtr start, IntPtr end);

        [DllImport("advapi32.dll")]
        static extern int CloseTrace(ulong handle);

        [DllImport("advapi32.dll")]
        static extern int EnableTraceEx2(ulong session, ref Guid provider, uint controlCode, byte level,
            ulong matchAny, ulong matchAll, uint timeout, IntPtr parameters);

        // Microsoft-Windows-DNS-Client: tells us which name each IP came from (for the Domains view).
        static Guid DnsClient = new Guid("1C95126E-7EEA-49A9-A3FE-A378B03DDB4D");
        const int DnsClientData1 = 0x1C95126E;
        public static bool DnsNames; // DNS-Client events enabled

        [DllImport("advapi32.dll")]
        static extern int TraceSetInformation(ulong handle, int infoClass, IntPtr info, int length);

        [UnmanagedFunctionPointer(CallingConvention.StdCall)]
        delegate void EventRecordCallback(IntPtr record);

        const int ERROR_ALREADY_EXISTS = 183;
        const uint EVENT_TRACE_CONTROL_STOP = 1;
        const int EVENT_TRACE_REAL_TIME_MODE = 0x100;
        const int EVENT_TRACE_SYSTEM_LOGGER_MODE = 0x2000000;
        const int EVENT_TRACE_FLAG_NETWORK_TCPIP = 0x10000;
        const int WNODE_FLAG_TRACED_GUID = 0x20000;
        const int PROCESS_TRACE_MODE_REAL_TIME = 0x100;
        const int PROCESS_TRACE_MODE_EVENT_RECORD = 0x10000000;
        const int TraceSystemTraceEnableFlagsInfo = 4;
        const int PropsSize = 120;  // sizeof(EVENT_TRACE_PROPERTIES) on 64-bit
        // sizeof(EVENT_TRACE_LOGFILEW) on 64-bit = 448: LoggerName@8, ProcessTraceMode@28, CurrentEvent@32 (88 bytes),
        // LogfileHeader@120 (TRACE_LOGFILE_HEADER, 280 bytes), BufferCallback@400, EventRecordCallback@424.
        const int LogfileSize = 448;

        // Data1 of the TcpIp and UdpIp kernel event class GUIDs
        const int TcpIpData1 = unchecked((int)0x9a280ac0);
        const int UdpIpData1 = unchecked((int)0xbf3a50c5);

        static readonly object sync = new object();
        static Dictionary<int, long[]> pending = new Dictionary<int, long[]>(); // pid -> [downloaded, uploaded]
        static EventRecordCallback callback; // kept alive so the GC doesn't collect it
        static IntPtr logfile = IntPtr.Zero, loggerName = IntPtr.Zero;
        static ulong consumer;
        static Thread thread;

        public static bool Running;
        public static string Error;

        static IntPtr AllocZeroed(int size)
        {
            IntPtr p = Marshal.AllocHGlobal(size);
            Marshal.Copy(new byte[size], 0, p, size);
            return p;
        }

        static IntPtr MakeProperties()
        {
            int size = PropsSize + 1024;
            IntPtr p = AllocZeroed(size);
            Marshal.WriteInt32(p, 0, size);                     // Wnode.BufferSize
            Marshal.Copy(Guid.NewGuid().ToByteArray(), 0, IntPtr.Add(p, 24), 16); // Wnode.Guid
            Marshal.WriteInt32(p, 40, 1);                       // Wnode.ClientContext = QPC clock
            Marshal.WriteInt32(p, 44, WNODE_FLAG_TRACED_GUID);  // Wnode.Flags
            Marshal.WriteInt32(p, 48, 64);                      // BufferSize (KB)
            Marshal.WriteInt32(p, 52, 4);                       // MinimumBuffers
            Marshal.WriteInt32(p, 56, 32);                      // MaximumBuffers
            Marshal.WriteInt32(p, 64, EVENT_TRACE_REAL_TIME_MODE | EVENT_TRACE_SYSTEM_LOGGER_MODE); // LogFileMode
            Marshal.WriteInt32(p, 68, 1);                       // FlushTimer (seconds)
            Marshal.WriteInt32(p, 72, EVENT_TRACE_FLAG_NETWORK_TCPIP); // EnableFlags
            Marshal.WriteInt32(p, 116, PropsSize);              // LoggerNameOffset
            return p;
        }

        static void StopSession()
        {
            IntPtr props = MakeProperties();
            try { ControlTrace(0, SessionName, props, EVENT_TRACE_CONTROL_STOP); }
            finally { Marshal.FreeHGlobal(props); }
        }

        public static void Start()
        {
            if (Running) return;
            if (IntPtr.Size != 8)
            {
                Error = "Data usage needs 64-bit Windows.";
                return;
            }
            try
            {
                ulong session;
                IntPtr props = MakeProperties();
                int r;
                try
                {
                    r = StartTrace(out session, SessionName, props);
                    if (r == ERROR_ALREADY_EXISTS)
                    {
                        StopSession(); // left over from a previous run that didn't exit cleanly
                        Marshal.FreeHGlobal(props);
                        props = MakeProperties();
                        r = StartTrace(out session, SessionName, props);
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(props);
                }
                if (r != 0)
                {
                    Error = "Couldn't start network tracing (error " + r + ").";
                    return;
                }

                // Belt and braces: also set the kernel flags through the newer API.
                IntPtr mask = AllocZeroed(32);
                try
                {
                    Marshal.WriteInt32(mask, 0, EVENT_TRACE_FLAG_NETWORK_TCPIP);
                    TraceSetInformation(session, TraceSystemTraceEnableFlagsInfo, mask, 32);
                }
                finally
                {
                    Marshal.FreeHGlobal(mask);
                }

                // Also listen to DNS lookups, so remote IPs can be shown as names. Optional.
                try { DnsNames = EnableTraceEx2(session, ref DnsClient, 1 /* enable */, 5, ulong.MaxValue, 0, 0, IntPtr.Zero) == 0; }
                catch { DnsNames = false; }

                loggerName = Marshal.StringToHGlobalUni(SessionName);
                logfile = AllocZeroed(LogfileSize);
                Marshal.WriteIntPtr(logfile, 8, loggerName); // LoggerName
                Marshal.WriteInt32(logfile, 28, PROCESS_TRACE_MODE_REAL_TIME | PROCESS_TRACE_MODE_EVENT_RECORD);
                callback = OnEvent;
                Marshal.WriteIntPtr(logfile, 424, Marshal.GetFunctionPointerForDelegate(callback)); // EventRecordCallback

                consumer = OpenTrace(logfile);
                if (consumer == ulong.MaxValue)
                {
                    Error = "Couldn't open network tracing (error " + Marshal.GetLastWin32Error() + ").";
                    StopSession();
                    return;
                }

                ulong h = consumer;
                thread = new Thread(() =>
                {
                    try { ProcessTrace(new[] { h }, 1, IntPtr.Zero, IntPtr.Zero); }
                    catch { }
                    Running = false;
                });
                thread.IsBackground = true;
                thread.Name = "NetTrain ETW";
                thread.Start();
                Running = true;
                Error = null;
            }
            catch (Exception e)
            {
                Error = "Data usage unavailable: " + e.Message;
            }
        }

        public static void Stop()
        {
            try
            {
                StopSession(); // makes ProcessTrace return
                if (consumer != 0 && consumer != ulong.MaxValue) CloseTrace(consumer);
                consumer = 0;
            }
            catch
            {
            }
            Running = false;
        }

        // EVENT_RECORD (64-bit): ProviderId @24, EventDescriptor.Opcode @45, UserDataLength @86, UserData @96.
        // TcpIp/UdpIp send+receive payloads start with PID (uint32) and size (uint32).
        static void OnEvent(IntPtr rec)
        {
            try
            {
                if (Marshal.ReadInt32(rec, 24) == DnsClientData1) { OnDnsEvent(rec); return; }
                byte op = Marshal.ReadByte(rec, 45);
                if (op != 10 && op != 11 && op != 26 && op != 27) return; // Send, Recv, SendIPV6, RecvIPV6
                int d1 = Marshal.ReadInt32(rec, 24);
                if (d1 != TcpIpData1 && d1 != UdpIpData1) return;
                int len = Marshal.ReadInt16(rec, 86) & 0xFFFF;
                if (len < 8) return;
                IntPtr data = Marshal.ReadIntPtr(rec, 96);
                int pid = Marshal.ReadInt32(data, 0);
                int size = Marshal.ReadInt32(data, 4);
                if (size <= 0) return;

                IpKey remote = default(IpKey);
                bool haveRemote = false;
                if (op < 26 && len >= 16)
                {
                    uint daddr = (uint)Marshal.ReadInt32(data, 8), saddr = (uint)Marshal.ReadInt32(data, 12);
                    if ((daddr & 0xFF) == 127 || (saddr & 0xFF) == 127) return; // loopback isn't internet traffic
                    IpKey d = IpKey.V4(daddr), s = IpKey.V4(saddr);
                    remote = IsLocal(d) ? s : d; // whichever end isn't this PC
                    haveRemote = true;
                }
                else if (op >= 26 && len >= 24 && IsV6Loopback(data, 8))
                {
                    return;
                }
                else if (op >= 26 && len >= 40)
                {
                    IpKey d = IpKey.V6(data, 8), s = IpKey.V6(data, 24);
                    remote = IsLocal(d) ? s : d;
                    haveRemote = true;
                }

                int dir = (op == 10 || op == 26) ? 1 : 0; // Send = upload, Recv = download
                lock (sync)
                {
                    long[] v;
                    if (!pending.TryGetValue(pid, out v)) { v = new long[2]; pending[pid] = v; }
                    v[dir] += size;
                    if (haveRemote)
                    {
                        var key = new RemoteKey { Pid = pid, Ip = remote };
                        long b;
                        pendingRemote.TryGetValue(key, out b);
                        pendingRemote[key] = b + size;
                    }
                }
            }
            catch
            {
            }
        }

        static bool IsV6Loopback(IntPtr data, int offset)
        {
            for (int i = 0; i < 15; i++)
                if (Marshal.ReadByte(data, offset + i) != 0) return false;
            return Marshal.ReadByte(data, offset + 15) == 1;
        }

        // ---------- remote addresses and DNS names (Domains view) ----------

        static Dictionary<RemoteKey, long> pendingRemote = new Dictionary<RemoteKey, long>();
        static readonly Dictionary<IpKey, string> names = new Dictionary<IpKey, string>();
        static volatile HashSet<IpKey> localAddresses = new HashSet<IpKey>();

        public static void SetLocalAddresses(IEnumerable<System.Net.IPAddress> addresses)
        {
            var set = new HashSet<IpKey>();
            foreach (var a in addresses) set.Add(IpKey.From(a));
            localAddresses = set;
        }

        static bool IsLocal(IpKey ip)
        {
            return localAddresses.Contains(ip);
        }

        // Bytes per (process, remote IP) since the last call.
        public static Dictionary<RemoteKey, long> DrainRemote()
        {
            lock (sync)
            {
                var d = pendingRemote;
                pendingRemote = new Dictionary<RemoteKey, long>();
                return d;
            }
        }

        public static string NameFor(IpKey ip)
        {
            lock (names)
            {
                string n;
                return names.TryGetValue(ip, out n) ? n : null;
            }
        }

#if PREVIEW
        public static void PreviewName(System.Net.IPAddress ip, string name)
        {
            lock (names) names[IpKey.From(ip)] = name;
            DnsNames = true;
        }
#endif

        public static bool AnyNameContains(string text)
        {
            lock (names) return names.Values.Any(n => n.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0);
        }

        // DNS-Client event 3008 (query completed): QueryName, QueryType (u32), QueryOptions (u64),
        // QueryStatus (u32), QueryResults ("1.2.3.4;::ffff:1.2.3.4;type: 5 cname.example;").
        static void OnDnsEvent(IntPtr rec)
        {
            if ((Marshal.ReadInt16(rec, 40) & 0xFFFF) != 3008) return;
            int len = Marshal.ReadInt16(rec, 86) & 0xFFFF;
            IntPtr data = Marshal.ReadIntPtr(rec, 96);
            int pos = 0;
            string name = ReadString(data, len, ref pos);
            if (string.IsNullOrEmpty(name) || pos + 16 > len) return;
            int status = Marshal.ReadInt32(data, pos + 12);
            pos += 16;
            if (status != 0) return;
            string results = ReadString(data, len, ref pos);
            if (string.IsNullOrEmpty(results)) return;

            name = name.Trim().TrimEnd('.').ToLowerInvariant();
            foreach (string part in results.Split(';'))
            {
                string token = part.Trim();
                if (token.StartsWith("::ffff:", StringComparison.OrdinalIgnoreCase)) token = token.Substring(7);
                System.Net.IPAddress ip;
                if (token.Length == 0 || !System.Net.IPAddress.TryParse(token, out ip)) continue;
                lock (names)
                {
                    if (names.Count > 20000) names.Clear();
                    names[IpKey.From(ip)] = name;
                }
            }
        }

        static string ReadString(IntPtr data, int len, ref int pos)
        {
            int start = pos;
            while (pos + 1 < len && Marshal.ReadInt16(data, pos) != 0) pos += 2;
            string s = Marshal.PtrToStringUni(IntPtr.Add(data, start), (pos - start) / 2);
            pos += 2; // skip the terminator
            return s;
        }

        // Bytes per process since the last call: [downloaded, uploaded].
        public static Dictionary<int, long[]> DrainSplit()
        {
            lock (sync)
            {
                var d = pending;
                pending = new Dictionary<int, long[]>();
                return d;
            }
        }

        // Same, as one total per process (used by the self-test).
        public static Dictionary<int, long> Drain()
        {
            var d = new Dictionary<int, long>();
            foreach (var kv in DrainSplit()) d[kv.Key] = kv.Value[0] + kv.Value[1];
            return d;
        }
    }

    // An IPv4 or IPv6 address as two numbers (IPv4 stored as an IPv4-mapped IPv6 address).
    public struct IpKey : IEquatable<IpKey>
    {
        public ulong Hi, Lo;

        public static IpKey V4(uint networkOrder)
        {
            return new IpKey { Hi = 0, Lo = 0x0000FFFF00000000UL | (ulong)(uint)System.Net.IPAddress.NetworkToHostOrder((int)networkOrder) };
        }

        public static IpKey V6(IntPtr data, int offset)
        {
            ulong hi = 0, lo = 0;
            for (int i = 0; i < 8; i++) hi = (hi << 8) | Marshal.ReadByte(data, offset + i);
            for (int i = 8; i < 16; i++) lo = (lo << 8) | Marshal.ReadByte(data, offset + i);
            return new IpKey { Hi = hi, Lo = lo };
        }

        public static IpKey From(System.Net.IPAddress a)
        {
            byte[] b = a.GetAddressBytes();
            if (b.Length == 4)
                return new IpKey { Hi = 0, Lo = 0x0000FFFF00000000UL | ((ulong)b[0] << 24) | ((ulong)b[1] << 16) | ((ulong)b[2] << 8) | b[3] };
            ulong hi = 0, lo = 0;
            for (int i = 0; i < 8; i++) hi = (hi << 8) | b[i];
            for (int i = 8; i < 16; i++) lo = (lo << 8) | b[i];
            if (hi == 0 && (lo >> 32) == 0xFFFF) return new IpKey { Hi = 0, Lo = lo }; // ::ffff:a.b.c.d
            return new IpKey { Hi = hi, Lo = lo };
        }

        public bool IsV4 { get { return Hi == 0 && (Lo >> 32) == 0xFFFF; } }

        public override string ToString()
        {
            if (IsV4) return ((Lo >> 24) & 0xFF) + "." + ((Lo >> 16) & 0xFF) + "." + ((Lo >> 8) & 0xFF) + "." + (Lo & 0xFF);
            var b = new byte[16];
            for (int i = 0; i < 8; i++) b[i] = (byte)(Hi >> (56 - i * 8));
            for (int i = 0; i < 8; i++) b[8 + i] = (byte)(Lo >> (56 - i * 8));
            return new System.Net.IPAddress(b).ToString();
        }

        public bool Equals(IpKey o) { return Hi == o.Hi && Lo == o.Lo; }
        public override bool Equals(object o) { return o is IpKey && Equals((IpKey)o); }
        public override int GetHashCode() { return (Hi ^ (Lo * 0x9E3779B97F4A7C15UL)).GetHashCode(); }
    }

    public struct RemoteKey : IEquatable<RemoteKey>
    {
        public int Pid;
        public IpKey Ip;
        public bool Equals(RemoteKey o) { return Pid == o.Pid && Ip.Equals(o.Ip); }
        public override bool Equals(object o) { return o is RemoteKey && Equals((RemoteKey)o); }
        public override int GetHashCode() { return Pid * 397 ^ Ip.GetHashCode(); }
    }
}
