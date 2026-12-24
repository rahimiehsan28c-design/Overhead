using CommunityToolkit.Mvvm.ComponentModel;
using System.Globalization;
using System.Text;

namespace Overhead.Services;

public record Sample(DateTime Time, double CpuLoad, double MaxThread, double CpuTemp, double CpuClock, double CpuPower,
    double GpuLoad, double GpuTemp, double GpuClock, double GpuPower, double VramUsed, double VramTotal, double SharedUsed,
    double RamUsedGb, double RamPct, ulong Throttle)
{
    public const string CsvHeader = "time,cpu_load,max_thread,cpu_temp,cpu_clock_max,cpu_power,gpu_load,gpu_temp,gpu_clock,gpu_power,vram_used_mb,vram_total_mb,shared_used_mb,ram_used_gb,ram_pct,nv_throttle";
    public string ToCsv() => string.Join(",", Time.ToString("o"), F(CpuLoad), F(MaxThread), F(CpuTemp), F(CpuClock), F(CpuPower),
        F(GpuLoad), F(GpuTemp), F(GpuClock), F(GpuPower), F(VramUsed), F(VramTotal), F(SharedUsed), F(RamUsedGb), F(RamPct), Throttle.ToString("x"));
    private static string F(double v) => double.IsNaN(v) ? "" : v.ToString("0.##", CultureInfo.InvariantCulture);
}

public partial class Stat : ObservableObject
{
    public string Name { get; }
    private readonly string _fmt;
    private double? _cur; private double _min, _max, _sum; private int _n;
    public Stat(string name, string fmt = "0.0") { Name = name; _fmt = fmt; Reset(); }
    public void Add(double? v)
    {
        _cur = v is double d && !double.IsNaN(d) ? d : null;
        if (_cur is double x) { _min = Math.Min(_min, x); _max = Math.Max(_max, x); _sum += x; _n++; }
    }
    public void Reset() { _cur = null; _min = double.MaxValue; _max = double.MinValue; _sum = 0; _n = 0; }
    public void Notify() => OnPropertyChanged(string.Empty);
    public double? Max => _n > 0 ? _max : null;
    private string T(double? v) => v is double d ? d.ToString(_fmt) : "Unavailable";
    public string Cur => T(_cur);
    public string Min => T(_n > 0 ? _min : null);
    public string Avg => T(_n > 0 ? _sum / _n : null);
    public string MaxText => T(Max);
}

public record ResourceSnapshot(double DedicatedMb, double SharedMb, double RamGb, double CpuPct)
{
    /// <summary>Recovered = before - after; negative means usage increased. Nothing is clamped.</summary>
    public static string Compare(ResourceSnapshot b, ResourceSnapshot a)
    {
        var sb = new StringBuilder();
        sb.AppendLine($"{"",-18}{"BEFORE",12}{"AFTER",12}{"RECOVERED",12}");
        sb.AppendLine($"{"Dedicated VRAM",-18}{b.DedicatedMb,9:N0} MB{a.DedicatedMb,9:N0} MB{b.DedicatedMb - a.DedicatedMb,9:N0} MB");
        sb.AppendLine($"{"Shared GPU memory",-18}{b.SharedMb,9:N0} MB{a.SharedMb,9:N0} MB{b.SharedMb - a.SharedMb,9:N0} MB");
        sb.AppendLine($"{"System RAM",-18}{b.RamGb,9:N1} GB{a.RamGb,9:N1} GB{b.RamGb - a.RamGb,9:N1} GB");
        sb.Append($"{"CPU utilization",-18}{b.CpuPct,10:N1} %{a.CpuPct,10:N1} %{b.CpuPct - a.CpuPct,9:N1} pp");
        return sb.ToString();
    }
}

public static class BottleneckAnalyzer
{
    /// <summary>Evidence-based hints over a window of samples. Returns human-readable findings with confidence.</summary>
    public static List<string> Analyze(IReadOnlyList<Sample> w, float cpuTempWarn, float gpuTempWarn, FrameSummary? f = null)
    {
        var r = new List<string>();
        if (f != null)
        {
            // Primary signal: GPU busy time vs frame time (PresentMon). Utilization-only rules below are secondary.
            if (f.GpuBoundFrac is double gb && f.AvgGpuBusyMs is double busy)
            {
                double idle = f.AvgFrameMs - busy;
                double maxThread = w.Count > 0 ? w.Where(s => !double.IsNaN(s.MaxThread)).Select(s => s.MaxThread).DefaultIfEmpty(0).Average() : 0;
                if (gb >= 0.8)
                    r.Add($"GPU-bound (confidence: high) — GPU busy ≥90% of frame time in {gb:P0} of frames (avg {busy:0.0} of {f.AvgFrameMs:0.0} ms). " +
                          "More FPS needs less GPU work per frame (DLSS mode, RT/texture settings) or GPU tuning; closing background apps or CPU tuning will help little.");
                else if (gb <= 0.4)
                    r.Add($"CPU/engine-bound (confidence: high) — GPU sits idle ~{idle:0.0} ms per frame (busy {busy:0.0} of {f.AvgFrameMs:0.0} ms); avg busiest CPU thread {maxThread:0}%. " +
                          "Population density, RAM speed/latency (XMP) and background CPU load matter most here; GPU overclocking will help little.");
                else
                    r.Add($"Mixed CPU/GPU limitation (confidence: medium) — GPU-bound in {gb:P0} of frames. Scenes alternate between limits.");
            }
            else r.Add("Frame data present but GPU busy time is unavailable (needs PresentMon 2.x); CPU/GPU-bound verdict falls back to utilization.");

            if (f.Spikes > 0)
            {
                double growth = w.Count > 1 ? w[^1].SharedUsed - w[0].SharedUsed : 0;
                r.Add($"{f.Spikes} frame-time spikes (>2× median) in {f.Seconds:0}s" +
                      (growth > 150 ? $" while shared GPU memory grew {growth:N0} MB — consistent with VRAM overflow/paging (confidence: medium)." : "."));
            }
        }
        if (w.Count < 10) { r.Add("Collecting data (need at least 10 samples)."); return r; }
        double Frac(Func<Sample, bool> f) => w.Count(f) / (double)w.Count;
        var mins = (w[^1].Time - w[0].Time).TotalMinutes;

        if (w[^1].VramTotal > 0)
        {
            double near = Frac(s => s.VramUsed >= 0.9 * s.VramTotal);
            double growth = w[^1].SharedUsed - w[0].SharedUsed;
            if (near > 0.6 && growth > 200)
                r.Add($"Possible VRAM pressure (confidence: high) — dedicated VRAM ≥90% of capacity in {near:P0} of samples and shared GPU memory grew {growth:N0} MB over {mins:0.#} min.");
            else if (near > 0.6)
                r.Add($"VRAM near capacity (confidence: medium) — ≥90% in {near:P0} of samples; shared memory has not grown, so spill-over is not evident.");
        }
        double pwr = Frac(s => (s.Throttle & 0x4) != 0);
        if (pwr > 0.5) r.Add($"GPU power limited (confidence: high) — NVIDIA reports a power-cap condition in {pwr:P0} of samples.");
        double therm = Frac(s => (s.Throttle & 0x68) != 0);
        if (therm > 0.2) r.Add($"GPU thermal/hardware slowdown (confidence: high) — reported by the driver in {therm:P0} of samples.");
        double thread = Frac(s => s.MaxThread >= 90), gpuLow = Frac(s => s.GpuLoad < 85);
        if (f?.GpuBoundFrac == null && thread > 0.5 && gpuLow > 0.5)
            r.Add($"Possible CPU limitation (confidence: medium) — a CPU thread was ≥90% in {thread:P0} of samples while GPU load was <85% in {gpuLow:P0}. No frame-time data, so this is inferred from utilization only.");
        double gpuHigh = Frac(s => s.GpuLoad >= 95);
        if (f?.GpuBoundFrac == null && gpuHigh > 0.6) r.Add($"Likely GPU-bound (confidence: medium) — GPU load ≥95% in {gpuHigh:P0} of samples.");
        if (w[^1].RamPct >= 90) r.Add($"System RAM pressure (confidence: medium) — {w[^1].RamPct:0}% in use.");
        if (Frac(s => s.CpuTemp >= cpuTempWarn) > 0.3) r.Add($"CPU temperature at or above {cpuTempWarn:0} °C for a sustained period.");
        if (Frac(s => s.GpuTemp >= gpuTempWarn) > 0.3) r.Add($"GPU temperature at or above {gpuTempWarn:0} °C for a sustained period.");
        if (r.Count == 0) r.Add($"No sustained bottleneck indicators in the last {mins:0.#} min.");
        return r;
    }
}
