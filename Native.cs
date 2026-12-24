using System.Runtime.InteropServices;
using System.Text;

namespace Overhead;

public readonly record struct ProcQuery(string? Path, bool Critical, ulong IoBytes, long CreationTime, long CpuTime);

public static class Native
{
    private const uint QueryLimited = 0x1000;
    [DllImport("kernel32.dll")] private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")] private static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder sb, ref int size);
    [DllImport("kernel32.dll")] private static extern bool IsProcessCritical(IntPtr h, out bool critical);
    [DllImport("kernel32.dll")] private static extern bool GetProcessIoCounters(IntPtr h, out IoCounters c);
    [DllImport("kernel32.dll")] private static extern bool GetProcessTimes(IntPtr h, out long creation, out long exit, out long kernel, out long user);
    [DllImport("psapi.dll")] private static extern bool GetPerformanceInfo(out PerfInfo p, uint size);

    [StructLayout(LayoutKind.Sequential)] private struct IoCounters { public ulong ReadOps, WriteOps, OtherOps, ReadBytes, WriteBytes, OtherBytes; }

    [StructLayout(LayoutKind.Sequential)]
    public struct PerfInfo
    {
        public uint cb;
        public UIntPtr CommitTotal, CommitLimit, CommitPeak, PhysicalTotal, PhysicalAvailable, SystemCache, KernelTotal, KernelPaged, KernelNonpaged, PageSize;
        public uint HandleCount, ProcessCount, ThreadCount;
    }

    /// <summary>Reads identity and counters with PROCESS_QUERY_LIMITED_INFORMATION (works for most processes without admin).</summary>
    public static ProcQuery Query(int pid)
    {
        var h = OpenProcess(QueryLimited, false, pid);
        if (h == IntPtr.Zero) return new(null, false, 0, 0, -1);
        try
        {
            var sb = new StringBuilder(1024); int n = sb.Capacity;
            string? path = QueryFullProcessImageName(h, 0, sb, ref n) ? sb.ToString() : null;
            IsProcessCritical(h, out var crit);
            ulong io = GetProcessIoCounters(h, out var c) ? c.ReadBytes + c.WriteBytes + c.OtherBytes : 0;
            long cpu = GetProcessTimes(h, out var cr, out _, out var k, out var u) ? k + u : -1;
            return new(path, crit, io, cr, cpu);
        }
        finally { CloseHandle(h); }
    }

    /// <summary>(totalGb, availGb, commitGb, commitLimitGb, cacheGb)</summary>
    public static (double total, double avail, double commit, double limit, double cache)? Memory()
    {
        if (!GetPerformanceInfo(out var p, (uint)Marshal.SizeOf<PerfInfo>())) return null;
        double pg = (double)p.PageSize / (1 << 30);
        return ((double)p.PhysicalTotal * pg, (double)p.PhysicalAvailable * pg, (double)p.CommitTotal * pg, (double)p.CommitLimit * pg, (double)p.SystemCache * pg);
    }
}
