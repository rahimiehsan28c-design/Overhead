using System.Diagnostics;
using System.Globalization;
using System.IO;

namespace Overhead.Services;

/// <param name="Generated">true = frame-generation frame, false = rendered by the app, null = PresentMon can't tell</param>
public readonly record struct Frame(DateTime Time, double FrameMs, double? GpuBusyMs, bool? Generated);

public record FrameSummary(int Frames, double Seconds, double AvgFps, double Low1Fps, double AvgFrameMs, double? AvgGpuBusyMs,
    double? GpuBoundFrac, int Spikes, double? RenderedFps)
{
    public static FrameSummary? From(IReadOnlyList<Frame> f)
    {
        if (f.Count < 20) return null;
        double secs = f.Sum(x => x.FrameMs) / 1000;
        if (secs <= 0) return null;
        var sorted = f.Select(x => x.FrameMs).OrderByDescending(x => x).ToList();
        int worst = Math.Max(1, sorted.Count / 100);
        double low1 = 1000 / sorted.Take(worst).Average();
        double median = sorted[sorted.Count / 2];
        int spikes = f.Count(x => x.FrameMs > 2 * median && x.FrameMs > median + 8);

        // GPU-bound test uses rendered frames only; generated frames have no meaningful GPU-busy/frame-time relation.
        var rendered = f.Where(x => x.Generated != true).ToList();
        var withGpu = rendered.Where(x => x.GpuBusyMs.HasValue).ToList();
        double? gpuBusy = withGpu.Count > 0 ? withGpu.Average(x => x.GpuBusyMs!.Value) : null;
        double? bound = withGpu.Count > 0 ? withGpu.Count(x => x.GpuBusyMs >= 0.9 * x.FrameMs) / (double)withGpu.Count : null;
        double? renderedFps = f.Any(x => x.Generated.HasValue) ? f.Count(x => x.Generated == false) / secs : null;
        return new(f.Count, secs, f.Count / secs, low1, secs * 1000 / f.Count, gpuBusy, bound, spikes, renderedFps);
    }
}

/// <summary>Runs PresentMon 2.x (user-supplied exe) and parses its CSV stream. ETW-based: no injection into the game.</summary>
public sealed class FrameService : IDisposable
{
    private readonly object _lock = new();
    private readonly List<Frame> _frames = new();
    private Process? _proc;
    public string Status { get; private set; } = "Not running";
    public bool Running => _proc is { HasExited: false };

    public bool Start(string presentMonPath, string processName)
    {
        Stop();
        if (!File.Exists(presentMonPath)) { Status = "PresentMon executable not found — set its path in Settings"; return false; }
        var psi = new ProcessStartInfo(presentMonPath,
            $"--process_name \"{processName}.exe\" --output_stdout --no_console_stats --stop_existing_session --session_name Overhead_PM")
        { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        try
        {
            _proc = Process.Start(psi)!;
            var p = _proc;
            _ = Task.Run(() => ReadLoop(p));
            _ = Task.Run(async () =>
            {
                var err = await p.StandardError.ReadToEndAsync();
                if (!string.IsNullOrWhiteSpace(err)) Status = "PresentMon: " + err.Trim().Split('\n')[0] +
                    (err.Contains("ccess") ? " — run Overhead as administrator or join the 'Performance Log Users' group" : "");
            });
            Status = $"Capturing frames for {processName}.exe";
            return true;
        }
        catch (Exception ex) { Status = "Could not start PresentMon: " + ex.Message; return false; }
    }

    private void ReadLoop(Process p)
    {
        int iFrame = -1, iGpu = -1, iType = -1;
        string? line;
        while ((line = p.StandardOutput.ReadLine()) != null)
        {
            var c = line.Split(',');
            if (iFrame < 0)
            {
                iFrame = Idx(c, "MsBetweenPresents", "FrameTime");
                iGpu = Idx(c, "MsGPUBusy", "GPUBusy");
                iType = Idx(c, "FrameType");
                continue;
            }
            if (c.Length <= iFrame || !TryNum(c[iFrame], out var ms) || ms <= 0 || ms > 2000) continue;
            double? gpu = iGpu >= 0 && iGpu < c.Length && TryNum(c[iGpu], out var g) ? g : null;
            bool? gen = iType >= 0 && iType < c.Length && c[iType] is { Length: > 0 } t && t != "NA" ? !t.Equals("Application", StringComparison.OrdinalIgnoreCase) : null;
            lock (_lock)
            {
                _frames.Add(new Frame(DateTime.Now, ms, gpu, gen));
                if (_frames.Count > 120_000) _frames.RemoveRange(0, 20_000);
            }
        }
        if (Status.StartsWith("Capturing")) Status = "PresentMon stopped";
    }

    private static int Idx(string[] header, params string[] names) =>
        Array.FindIndex(header, h => names.Any(n => h.Trim().Equals(n, StringComparison.OrdinalIgnoreCase)));

    internal static bool TryNum(string s, out double v) => double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v);

    public List<Frame> Since(DateTime t)
    {
        lock (_lock)
        {
            int i = _frames.FindIndex(f => f.Time >= t);
            return i < 0 ? new() : _frames.GetRange(i, _frames.Count - i);
        }
    }

    public void Stop()
    {
        try { if (_proc is { HasExited: false }) _proc.Kill(); } catch { }
        _proc?.Dispose(); _proc = null;
        if (Status.StartsWith("Capturing")) Status = "Stopped";
    }

    public void Dispose() => Stop();
}

public static class BenchmarkStore
{
    private static string FilePath => Path.Combine(Path.GetDirectoryName(AppSettings.DefaultPath)!, "benchmarks.json");
    public static List<BenchmarkResult> Load()
    {
        try { return System.Text.Json.JsonSerializer.Deserialize<List<BenchmarkResult>>(File.ReadAllText(FilePath)) ?? new(); }
        catch { return new(); }
    }
    public static void Save(IEnumerable<BenchmarkResult> runs)
    {
        try { Directory.CreateDirectory(Path.GetDirectoryName(FilePath)!); File.WriteAllText(FilePath, System.Text.Json.JsonSerializer.Serialize(runs.ToList())); }
        catch { }
    }
}

public record SpikeInfo(DateTime Time, double FrameMs, double? GpuBusyMs, string Cause)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public string Ms => $"{FrameMs:0} ms";
    public string Gpu => GpuBusyMs?.ToString("0.0") + (GpuBusyMs.HasValue ? " ms" : "n/a");
}

public static class SpikeAnalyzer
{
    /// <summary>Explains each frame-time spike using the GPU busy time of that frame and the telemetry sample around it.</summary>
    public static List<SpikeInfo> Explain(IReadOnlyList<Frame> frames, IReadOnlyList<Sample> samples, int max = 15)
    {
        var r = new List<SpikeInfo>();
        if (frames.Count < 20) return r;
        double median = frames.Select(f => f.FrameMs).OrderBy(x => x).ElementAt(frames.Count / 2);
        foreach (var f in frames.Where(f => f.FrameMs > 2 * median && f.FrameMs > median + 8).TakeLast(max))
        {
            int i = -1;
            for (int k = samples.Count - 1; k >= 0; k--) if (samples[k].Time <= f.Time.AddSeconds(1)) { i = k; break; }
            string cause;
            var s = i >= 0 ? samples[i] : null;
            double sharedJump = i > 0 && !double.IsNaN(samples[i].SharedUsed) && !double.IsNaN(samples[i - 1].SharedUsed) ? samples[i].SharedUsed - samples[i - 1].SharedUsed : 0;
            if (sharedJump > 50)
                cause = $"VRAM overflow — shared GPU memory jumped {sharedJump:N0} MB (textures paged to system RAM)";
            else if (f.GpuBusyMs is double gb && gb < 0.5 * f.FrameMs)
                cause = $"CPU/engine stall — GPU idle most of the frame" + (s != null && !double.IsNaN(s.MaxThread) ? $", busiest thread {s.MaxThread:0}%" : "") + " (asset streaming, shader compile or game logic)";
            else if (f.GpuBusyMs is double gb2 && gb2 >= 0.9 * f.FrameMs)
                cause = "GPU work spike — the GPU was busy the whole frame (heavy effect or scene change)";
            else cause = "Unclear — no single signal stands out";
            r.Add(new SpikeInfo(f.Time, f.FrameMs, f.GpuBusyMs, cause));
        }
        r.Reverse(); // newest first
        return r;
    }
}

public record BenchmarkResult(string Name, DateTime Time, FrameSummary S, double? AvgCpuTemp, double? AvgGpuTemp, double? PeakVramMb)
{
    public string Label => $"{Name} ({Time:HH:mm})";
    public string Fps => $"{S.AvgFps:0.0}";
    public string Low => $"{S.Low1Fps:0.0}";
    public string Rendered => S.RenderedFps?.ToString("0.0") ?? "n/a";
    public string GpuBound => S.GpuBoundFrac?.ToString("P0") ?? "n/a";
    public string Temps => $"{AvgCpuTemp:0}/{AvgGpuTemp:0} °C";
    public string Vram => $"{PeakVramMb:N0} MB";
    public string Delta { get; init; } = "baseline";
}
