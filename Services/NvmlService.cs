using System.Runtime.InteropServices;

namespace Overhead.Services;

/// <summary>P/Invoke over nvml.dll (ships with the NVIDIA driver). Every call is optional; failures leave values null.</summary>
public sealed class NvmlService : IDisposable
{
    private const string Dll = "nvml.dll";
    [StructLayout(LayoutKind.Sequential)] private struct Mem { public ulong Total, Free, Used; }

    [DllImport(Dll)] private static extern int nvmlInit_v2();
    [DllImport(Dll)] private static extern int nvmlShutdown();
    [DllImport(Dll)] private static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr d);
    [DllImport(Dll)] private static extern int nvmlDeviceGetMemoryInfo(IntPtr d, out Mem m);
    [DllImport(Dll)] private static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr d, out ulong r);
    [DllImport(Dll)] private static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr d, out uint mw);
    [DllImport(Dll)] private static extern int nvmlDeviceGetPowerUsage(IntPtr d, out uint mw);
    [DllImport(Dll)] private static extern int nvmlDeviceGetFanSpeed(IntPtr d, out uint pct);
    [DllImport(Dll)] private static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr d, out uint g);
    [DllImport(Dll)] private static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr d, out uint w);
    [DllImport(Dll)] private static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr d, out uint g);
    [DllImport(Dll)] private static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr d, out uint w);

    [DllImport(Dll)] private static extern int nvmlDeviceGetBAR1MemoryInfo(IntPtr d, out Mem m);
    [DllImport(Dll)] private static extern int nvmlSystemGetDriverVersion(System.Text.StringBuilder v, uint len);

    /// <summary>BAR1 aperture in MB; &gt; 256 MB means Resizable BAR is active.</summary>
    public double? Bar1Mb() { try { return IsAvailable && nvmlDeviceGetBAR1MemoryInfo(_dev, out var m) == 0 ? m.Total / 1048576.0 : null; } catch { return null; } }
    public string? DriverVersion() { try { var sb = new System.Text.StringBuilder(80); return IsAvailable && nvmlSystemGetDriverVersion(sb, 80) == 0 ? sb.ToString() : null; } catch { return null; } }
    public (uint gen, uint width)? MaxPcie() { try { return IsAvailable && nvmlDeviceGetMaxPcieLinkGeneration(_dev, out var g) == 0 && nvmlDeviceGetMaxPcieLinkWidth(_dev, out var w) == 0 ? (g, w) : null; } catch { return null; } }

    private readonly IntPtr _dev;
    private bool _init;
    public bool IsAvailable { get; }

    public NvmlService()
    {
        try
        {
            if (nvmlInit_v2() == 0) { _init = true; IsAvailable = nvmlDeviceGetHandleByIndex_v2(0, out _dev) == 0; }
        }
        catch (DllNotFoundException) { }
        catch (EntryPointNotFoundException) { }
    }

    public void Fill(HardwareMetrics m)
    {
        if (!IsAvailable) return;
        try
        {
            if (nvmlDeviceGetMemoryInfo(_dev, out var mem) == 0)
            { m.VramTotalMb = mem.Total / 1048576.0; m.VramUsedMb = mem.Used / 1048576.0; m.VramFreeMb = mem.Free / 1048576.0; }
            if (nvmlDeviceGetEnforcedPowerLimit(_dev, out var lim) == 0) m.PowerLimitW = lim / 1000f;
            if (nvmlDeviceGetPowerUsage(_dev, out var pw) == 0) m.GpuPower = pw / 1000f;
            if (nvmlDeviceGetFanSpeed(_dev, out var fan) == 0) m.FanPct = fan;
            if (nvmlDeviceGetCurrentClocksThrottleReasons(_dev, out var r) == 0) { m.Throttle = r; m.PerfCap = DecodeThrottle(r); }
            if (nvmlDeviceGetCurrPcieLinkGeneration(_dev, out var g) == 0 && nvmlDeviceGetCurrPcieLinkWidth(_dev, out var w) == 0)
            {
                nvmlDeviceGetMaxPcieLinkGeneration(_dev, out var mg); nvmlDeviceGetMaxPcieLinkWidth(_dev, out var mw);
                m.Pcie = $"Gen{g} x{w} (max Gen{mg} x{mw})";
            }
        }
        catch (EntryPointNotFoundException) { }
    }

    public static string DecodeThrottle(ulong r)
    {
        if (r == 0) return "None";
        var l = new List<string>();
        if ((r & 0x1) != 0) l.Add("Idle");
        if ((r & 0x2) != 0) l.Add("App clocks");
        if ((r & 0x4) != 0) l.Add("Power cap");
        if ((r & 0x8) != 0) l.Add("HW slowdown");
        if ((r & 0x10) != 0) l.Add("Sync boost");
        if ((r & 0x20) != 0) l.Add("SW thermal");
        if ((r & 0x40) != 0) l.Add("HW thermal");
        if ((r & 0x80) != 0) l.Add("Power brake");
        if ((r & 0x100) != 0) l.Add("Display clock");
        return string.Join(", ", l);
    }

    public void Dispose() { if (_init) { nvmlShutdown(); _init = false; } }
}
