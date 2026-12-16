// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2026 Mahdi Yazdani
using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;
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

                if (op < 26 && len >= 16)
                {
                    uint daddr = (uint)Marshal.ReadInt32(data, 8), saddr = (uint)Marshal.ReadInt32(data, 12);
                    if ((daddr & 0xFF) == 127 || (saddr & 0xFF) == 127) return; // loopback isn't internet traffic
                }
                else if (op >= 26 && len >= 24 && IsV6Loopback(data, 8))
                {
                    return;
                }

                int dir = (op == 10 || op == 26) ? 1 : 0; // Send = upload, Recv = download
                lock (sync)
                {
                    long[] v;
                    if (!pending.TryGetValue(pid, out v)) { v = new long[2]; pending[pid] = v; }
                    v[dir] += size;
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
}
