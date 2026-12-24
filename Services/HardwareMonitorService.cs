using LibreHardwareMonitor.Hardware;
using System.Text;

namespace Overhead.Services;

public class HardwareMetrics
{
    // CPU
    public string CpuModel { get; set; } = "Unknown";
    public float? CpuLoad { get; set; }
    public float? MaxThreadLoad { get; set; }
    public float? CpuTemp { get; set; }
    public float? CpuPower { get; set; }
    public float? CpuVoltage { get; set; }
    public float? CpuClockAvg { get; set; }
    public float? CpuClockMax { get; set; }
    public string ThreadLoads { get; set; } = "Unavailable";
    public float[] ThreadLoadArr { get; set; } = Array.Empty<float>();
    public string CoreClocks { get; set; } = "Unavailable";
    public string CoreTemps { get; set; } = "Unavailable";
    // GPU
    public string GpuModel { get; set; } = "No GPU detected";
    public float? GpuLoad { get; set; }
    public float? GpuTemp { get; set; }
    public float? GpuHotspot { get; set; }
    public float? GpuMemJunction { get; set; }
    public float? GpuClock { get; set; }
    public float? GpuMemClock { get; set; }
    public float? GpuPower { get; set; }
    public float? PowerLimitW { get; set; }
    public double? PowerPct => GpuPower is float p && PowerLimitW is float l && l > 0 ? p / l * 100 : null;
    public int? FanRpm { get; set; }
    public uint? FanPct { get; set; }
    public string PerfCap { get; set; } = "Unavailable";
    public string Pcie { get; set; } = "Unavailable";
    public ulong Throttle { get; set; }
    public string GpuThrottleText => PerfCap == "Unavailable" ? PerfCap
        : (Throttle & 0x4) != 0 ? "POWER LIMITED" : (Throttle & 0x68) != 0 ? "THERMAL / HW SLOWDOWN" : "No";
    // VRAM
    public double? VramTotalMb { get; set; }
    public double? VramUsedMb { get; set; }
    public double? VramFreeMb { get; set; }
    public double? AdapterDedicatedMb { get; set; }
    public double? SharedUsedMb { get; set; }
    public double? SharedMaxMb { get; set; }
    public double? ProcDedicatedSumMb { get; set; }
    public double? VramPct => VramTotalMb > 0 && VramUsedMb is double u ? u / VramTotalMb * 100 : null;
    public double VramUsedFrac => VramPct is double p ? Math.Clamp(p / 100, 0, 1) : 0;
    public double SharedFrac => SharedMaxMb > 0 && SharedUsedMb is double s ? Math.Clamp(s / SharedMaxMb.Value, 0, 1) : 0;
    // RAM
    public double RamTotalGb { get; set; }
    public double RamAvailGb { get; set; }
    public double RamUsedGb => RamTotalGb - RamAvailGb;
    public double RamPct => RamTotalGb > 0 ? RamUsedGb / RamTotalGb * 100 : 0;
    public double CommitGb { get; set; }
    public double CommitLimitGb { get; set; }
    public double CacheGb { get; set; }
    public float? PagefilePct { get; set; }
}

public sealed class HardwareMonitorService : IDisposable
{
    private readonly Computer _computer;
    private readonly UpdateVisitor _visitor = new();
    private readonly object _lock = new();

    public HardwareMonitorService(bool cpu = true, bool gpu = true)
    {
        _computer = new Computer { IsCpuEnabled = cpu, IsGpuEnabled = gpu, IsMemoryEnabled = false };
        _computer.Open();
    }

    public HardwareMetrics GetMetrics()
    {
        lock (_lock) _computer.Accept(_visitor);
        var m = new HardwareMetrics();
        bool discrete = false;
        foreach (var hw in _computer.Hardware)
        {
            if (hw.HardwareType == HardwareType.Cpu) ReadCpu(hw, m);
            else if (hw.HardwareType is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel)
            {
                if (discrete && hw.HardwareType == HardwareType.GpuIntel) continue;
                discrete |= hw.HardwareType != HardwareType.GpuIntel;
                ReadGpu(hw, m);
            }
        }
        return m;
    }

    private static void ReadCpu(IHardware hw, HardwareMetrics m)
    {
        m.CpuModel = hw.Name;
        var loads = new List<float>(); var clocks = new List<float>(); var temps = new List<float>();
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float v) continue;
            switch (s.SensorType)
            {
                case SensorType.Load when s.Name == "CPU Total": m.CpuLoad = v; break;
                case SensorType.Load when s.Name.Contains("Thread"): loads.Add(v); break;
                case SensorType.Clock when s.Name.Contains("Core #") && !s.Name.Contains("Effective"): clocks.Add(v); break;
                case SensorType.Temperature when s.Name.Contains("Package"): m.CpuTemp = v; break;
                case SensorType.Temperature when s.Name.Contains("Core #") && !s.Name.Contains("Distance"): temps.Add(v); break;
                case SensorType.Power when s.Name.Contains("Package"): m.CpuPower = v; break;
                case SensorType.Voltage when s.Name is "CPU Core" or "Core (SVID)" || s.Name.Contains("Vcore"): m.CpuVoltage = v; break;
            }
        }
        m.ThreadLoadArr = loads.ToArray();
        if (loads.Count > 0) { m.MaxThreadLoad = loads.Max(); m.ThreadLoads = string.Join(" ", loads.Select(x => $"{x,3:0}")); }
        if (clocks.Count > 0) { m.CpuClockAvg = clocks.Average(); m.CpuClockMax = clocks.Max(); m.CoreClocks = string.Join(" ", clocks.Select(x => $"{x:0}")); }
        if (temps.Count > 0) m.CoreTemps = string.Join(" ", temps.Select(x => $"{x:0}"));
    }

    private static void ReadGpu(IHardware hw, HardwareMetrics m)
    {
        m.GpuModel = hw.Name;
        foreach (var s in hw.Sensors)
        {
            if (s.Value is not float v) continue;
            switch (s.SensorType)
            {
                case SensorType.Load when s.Name == "GPU Core": m.GpuLoad = v; break;
                case SensorType.Temperature when s.Name == "GPU Core": m.GpuTemp = v; break;
                case SensorType.Temperature when s.Name.Contains("Hot Spot"): m.GpuHotspot = v; break;
                case SensorType.Temperature when s.Name.Contains("Memory Junction"): m.GpuMemJunction = v; break;
                case SensorType.Clock when s.Name == "GPU Core": m.GpuClock = v; break;
                case SensorType.Clock when s.Name == "GPU Memory": m.GpuMemClock = v; break;
                case SensorType.Power when s.Name.Contains("Package") || s.Name == "GPU Power": m.GpuPower ??= v; break;
                case SensorType.Fan: m.FanRpm = Math.Max(m.FanRpm ?? 0, (int)v); break;
            }
        }
    }

    public string Report()
    {
        var sb = new StringBuilder();
        lock (_lock)
            foreach (var hw in _computer.Hardware)
            {
                sb.AppendLine($"[{hw.HardwareType}] {hw.Name}");
                foreach (var s in hw.Sensors) sb.AppendLine($"   {s.SensorType,-12} {s.Name,-34} {(s.Value?.ToString("0.##") ?? "n/a")}");
            }
        return sb.Length == 0 ? "No LibreHardwareMonitor hardware detected." : sb.ToString();
    }

    public void Dispose() => _computer.Close();

    private sealed class UpdateVisitor : IVisitor
    {
        public void VisitComputer(IComputer c) => c.Traverse(this);
        public void VisitHardware(IHardware h) { h.Update(); foreach (var s in h.SubHardware) s.Accept(this); }
        public void VisitSensor(ISensor s) { }
        public void VisitParameter(IParameter p) { }
    }
}
