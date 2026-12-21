// Read-only Windows probes. Windows owns page placement and page file sizing.
using System;
using System.IO;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static class TreeBudget {
    internal const int DiskReserve = 12288; // MiB on every paging volume
    internal const int Maximum = 120000;   // decimal MB as understood by Lc0

    // A new step is at most 2 GB in engine units. Plan for up to 512 actual
    // bytes per extra visit instead of treating RamLimitMb as resident memory.
    internal static int Next(int current, int ceiling, long freeRam, long freeCommit,
                             bool ssd, long diskFree, bool slow) {
        if (current <= 0 || slow || freeRam < 1024) return current;
        long room = freeCommit - 3072;
        if (!ssd || diskFree < DiskReserve) room = Math.Min(room, freeRam - 4096);
        if (room < 256) return current;
        long increment = Math.Min(2000L, room * 1048576 / 512 * 184 / 1000000);
        return Math.Max(current, (int)Math.Min(Math.Min(Maximum, ceiling), current + increment));
    }

    internal static bool CanGrow(string go) {
        return System.Text.RegularExpressions.Regex.IsMatch(go,
            @"^go\s+infinite(?:\s+searchmoves(?:\s+[a-h][1-8][a-h][1-8][qrbn]?)+)?$");
    }

    [UnmanagedFunctionPointer(CallingConvention.Winapi, CharSet = CharSet.Unicode)]
    private delegate bool PageCallback(IntPtr context, IntPtr info, [MarshalAs(UnmanagedType.LPWStr)] string file);
    [DllImport("psapi.dll", ExactSpelling = true)]
    private static extern bool EnumPageFilesW(PageCallback callback, IntPtr context);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share,
        IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll")]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint code, byte[] query,
        int inputLength, [Out] byte[] output, int outputLength, out int returned, IntPtr overlapped);

    private static bool SolidState(string volume) {
        using (var h = CreateFile(@"\\.\" + volume, 0, 7, IntPtr.Zero, 3, 0, IntPtr.Zero)) {
            if (h.IsInvalid) return false;
            var query = new byte[12];
            query[0] = 7; // StorageDeviceSeekPenaltyProperty, PropertyStandardQuery
            var descriptor = new byte[32];
            int size;
            return DeviceIoControl(h, 0x002D1400, query, query.Length, descriptor, descriptor.Length,
                    out size, IntPtr.Zero) && size >= 9 && BitConverter.ToUInt32(descriptor,4) >= 9
                    && descriptor[8] == 0;
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PageFile {
        public uint bytes, reserved;
        public UIntPtr size, used, peak;
    }

    internal static string PageStats() {
        // These are system totals. No per-process attribution is implied.
        long used = 0, total = 0;
        try {
            if (EnumPageFilesW(delegate(IntPtr unused, IntPtr info, string file) {
                var f = (PageFile)Marshal.PtrToStructure(info,typeof(PageFile));
                total += (long)f.size.ToUInt64() * Environment.SystemPageSize;
                used += (long)f.used.ToUInt64() * Environment.SystemPageSize;
                return true;
            }, IntPtr.Zero))
                return " pageTotalMiB=" + total/1048576 + " pageUsedMiB=" + used/1048576;
        } catch (Exception) { }
        return " pageStats=unknown";
    }

    internal static string[] PagingVolumes() {
        var result = new List<string>();
        bool valid = true;
        try {
            bool ok = EnumPageFilesW(delegate(IntPtr unused, IntPtr info, string path) {
                if (path != null && path.StartsWith(@"\??\")) path = path.Substring(4);
                if (String.IsNullOrEmpty(path) || path.Length < 3 || path[1] != ':' || path[2] != '\\') {
                    valid = false;
                } else result.Add(path.Substring(0,2));
                return true;
            }, IntPtr.Zero);
            if (ok && valid && result.TrueForAll(SolidState)) return result.ToArray();
        } catch (Exception) { /* Unknown storage must never authorize paging. */ }
        return new string[0];
    }

    internal static long DiskFree(string[] volumes) {
        if (volumes.Length == 0) return 0;
        long free = Int64.MaxValue;
        try {
            foreach (var v in volumes) free = Math.Min(free, new DriveInfo(v).AvailableFreeSpace / 1048576);
        } catch (Exception) { return 0; }
        return free;
    }
}

// Localized Windows installations can still use the PDH English counter names.
// Missing counters disable latency sampling, never the memory guards.
internal sealed class DiskLatency : IDisposable {
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)]
    private static extern uint PdhOpenQuery(string source, IntPtr context, out IntPtr query);
    [DllImport("pdh.dll", CharSet=CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounter(IntPtr query, string path, IntPtr ctx, out IntPtr counter);
    [DllImport("pdh.dll")]
    private static extern uint PdhCollectQueryData(IntPtr query);
    [StructLayout(LayoutKind.Sequential)]
    private struct CounterValue { public uint status; public double value; }
    [DllImport("pdh.dll")]
    private static extern uint PdhGetFormattedCounterValue(IntPtr counter, uint format, IntPtr type, out CounterValue val);
    [DllImport("pdh.dll")]
    private static extern uint PdhCloseQuery(IntPtr query);
    private IntPtr query;
    private readonly List<IntPtr> counters = new List<IntPtr>();

    internal DiskLatency(string[] volumes) {
        if (volumes.Length == 0) return;
        try {
            if (PdhOpenQuery(null,IntPtr.Zero,out query) != 0) return;
            foreach (var v in volumes) {
                IntPtr h;
                if (PdhAddEnglishCounter(query, @"\LogicalDisk(" + v + @")\Avg. Disk sec/Transfer",
                                         IntPtr.Zero,out h) == 0) counters.Add(h);
            }
            PdhCollectQueryData(query);
        } catch (Exception) { Dispose(); }
    }
    internal int Milliseconds() {
        if (query == IntPtr.Zero || PdhCollectQueryData(query) != 0) return -1;
        int value = -1;
        foreach (var c in counters) {
            CounterValue reading;
            if (PdhGetFormattedCounterValue(c, 0x200, IntPtr.Zero, out reading) == 0 && reading.status <= 1)
                value = Math.Max(value,(int)(reading.value * 1000));
        }
        return value;
    }
    public void Dispose() {
        if (query != IntPtr.Zero) PdhCloseQuery(query);
        query = IntPtr.Zero;
    }
}
