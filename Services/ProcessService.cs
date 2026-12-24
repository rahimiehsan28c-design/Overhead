using CommunityToolkit.Mvvm.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace Overhead.Services;

public readonly record struct ProcKey(int Pid, long Start);

public record ProcData(ProcKey Key, string Name, string? Path, double RamMb, double DedicatedMb, double SharedMb, double GpuPct,
    double CpuPct, double DiskKBs, string Status, SafetyClass Safety, string Reason);

public partial class ProcessEntry : ObservableObject
{
    private static readonly Dictionary<string, ImageSource?> IconCache = new(StringComparer.OrdinalIgnoreCase);

    public ProcKey Key { get; }
    public int Pid => Key.Pid;
    public string Name { get; }
    public string? Path { get; }
    [ObservableProperty] private bool _isSelected;
    [ObservableProperty] private double _ramMb;
    [ObservableProperty] private double _dedicatedMb;
    [ObservableProperty] private double _sharedMb;
    [ObservableProperty] private double _gpuPct;
    [ObservableProperty] private double _cpuPct;
    [ObservableProperty] private double _diskKBs;
    [ObservableProperty] private string _status = "";
    [ObservableProperty] [NotifyPropertyChangedFor(nameof(CanSelect))] private SafetyClass _safety;
    [ObservableProperty] private string _reason = "";
    public bool CanSelect => Safety != SafetyClass.Red;

    public ProcessEntry(ProcData d) { Key = d.Key; Name = d.Name; Path = d.Path; Update(d); }

    public void Update(ProcData d)
    {
        RamMb = d.RamMb; DedicatedMb = d.DedicatedMb; SharedMb = d.SharedMb; GpuPct = d.GpuPct;
        CpuPct = d.CpuPct; DiskKBs = d.DiskKBs; Status = d.Status; Safety = d.Safety; Reason = d.Reason;
        if (!CanSelect) IsSelected = false;
    }

    public ImageSource? Icon
    {
        get
        {
            if (Path == null) return null;
            if (!IconCache.TryGetValue(Path, out var img))
            {
                try
                {
                    using var ic = System.Drawing.Icon.ExtractAssociatedIcon(Path);
                    if (ic != null) { img = Imaging.CreateBitmapSourceFromHIcon(ic.Handle, Int32Rect.Empty, BitmapSizeOptions.FromWidthAndHeight(16, 16)); img.Freeze(); }
                }
                catch { img = null; }
                IconCache[Path] = img;
            }
            return img;
        }
    }
}

public class ProcessService
{
    private readonly GpuCounters _gpu;
    private Dictionary<ProcKey, (long cpu, ulong io)> _prev = new();
    private long _prevStamp;

    public ProcessService(GpuCounters gpu) => _gpu = gpu;

    public List<ProcData> Scan(AppSettings s, GameProfile? profile)
    {
        var gpu = _gpu.ReadProcesses();
        long now = Stopwatch.GetTimestamp();
        double dt = _prevStamp == 0 ? 0 : (now - _prevStamp) / (double)Stopwatch.Frequency;
        _prevStamp = now;
        int cores = Environment.ProcessorCount;
        var games = new List<string>();
        if (profile != null)
        {
            if (!string.IsNullOrWhiteSpace(profile.GameProcessName)) games.Add(profile.GameProcessName);
            if (!string.IsNullOrWhiteSpace(profile.LauncherPath)) games.Add(System.IO.Path.GetFileNameWithoutExtension(profile.LauncherPath));
        }
        var protect = s.ProtectedApps.Concat(profile?.ProtectApps ?? new());
        var close = s.AllowApps.Concat(profile?.CloseApps ?? new());

        var list = new List<ProcData>(); var next = new Dictionary<ProcKey, (long, ulong)>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                if (p.Id == 0) continue;
                int session; double ws;
                try { session = p.SessionId; ws = p.WorkingSet64 / 1048576.0; } catch { continue; }
                var q = Native.Query(p.Id);
                var key = new ProcKey(p.Id, q.CreationTime);
                double cpu = 0, disk = 0;
                if (q.CpuTime >= 0)
                {
                    if (dt > 0 && _prev.TryGetValue(key, out var pr))
                    {
                        cpu = Math.Clamp((q.CpuTime - pr.cpu) / 1e7 / dt / cores * 100, 0, 100);
                        disk = (q.IoBytes - pr.io) / dt / 1024;
                    }
                    next[key] = (q.CpuTime, q.IoBytes);
                }
                var g = gpu.GetValueOrDefault(p.Id);
                var (safety, reason) = ProcessClassifier.Classify(p.ProcessName, q.Path, session, q.Critical, protect, close, games);
                list.Add(new ProcData(key, p.ProcessName, q.Path, ws, g.DedicatedMb, g.SharedMb, g.UtilPct, cpu, disk,
                    q.Path == null ? "Limited access" : dt > 0 && g.DedicatedMb >= 100 && g.UtilPct < 0.5 ? "Idle · holds VRAM" : "Running", safety, reason));
            }
        }
        _prev = next;
        return list;
    }

    private static readonly HashSet<string> NotGames = new(StringComparer.OrdinalIgnoreCase)
    {
        "dwm", "explorer", "Overhead", "chrome", "msedge", "msedgewebview2", "firefox", "opera", "brave", "Discord", "Spotify",
        "steam", "steamwebhelper", "EpicGamesLauncher", "EpicWebHelper", "Battle.net", "EADesktop", "obs64", "wallpaper64", "wallpaper32",
        "NVIDIA Overlay", "NVIDIA app", "Teams", "ms-teams", "Code", "devenv", "PresentMon", "MSIAfterburner", "RTSS"
    };

    /// <summary>Game heuristic: the process holding the most dedicated VRAM (≥300 MB) that is not a known
    /// non-game app, not in the Windows folder, not the launcher, and (if given) did not exist before launch.</summary>
    public static ProcData? PickGame(IEnumerable<ProcData> procs, ISet<int>? preexisting, string? launcherName)
    {
        var win = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        return procs.Where(p => p.DedicatedMb >= 300 && !NotGames.Contains(p.Name)
                                && !string.Equals(p.Name, launcherName, StringComparison.OrdinalIgnoreCase)
                                && !(p.Path?.StartsWith(win, StringComparison.OrdinalIgnoreCase) ?? false)
                                && (preexisting == null || !preexisting.Contains(p.Key.Pid)))
                    .OrderByDescending(p => p.DedicatedMb).FirstOrDefault();
    }

    /// <summary>True only if the same PID still exists with the same start time and executable (PID-reuse protection).</summary>
    public static bool IsSameProcessAlive(ProcessEntry e)
    {
        var q = Native.Query(e.Pid);
        return q.Path != null && q.CreationTime == e.Key.Start && string.Equals(q.Path, e.Path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Asks each process to close via its main window; returns those still running after the timeout.</summary>
    public static async Task<List<ProcessEntry>> CloseGracefullyAsync(IReadOnlyList<ProcessEntry> targets, int timeoutMs = 6000)
    {
        foreach (var e in targets.Where(t => t.CanSelect && IsSameProcessAlive(t)))
            try { using var p = Process.GetProcessById(e.Pid); p.CloseMainWindow(); } catch { }
        var sw = Stopwatch.StartNew();
        while (sw.ElapsedMilliseconds < timeoutMs && targets.Any(IsSameProcessAlive)) await Task.Delay(250);
        return targets.Where(IsSameProcessAlive).ToList();
    }

    public static async Task ForceCloseAsync(IEnumerable<ProcessEntry> targets)
    {
        foreach (var e in targets.Where(t => t.CanSelect && IsSameProcessAlive(t)))
            try { using var p = Process.GetProcessById(e.Pid); p.Kill(); await p.WaitForExitAsync(new CancellationTokenSource(3000).Token); } catch { }
    }
}

public record ClosedApp(DateTime Time, string Name, string? Path)
{
    public string TimeText => Time.ToString("HH:mm:ss");
    public bool CanRestore => Path != null && File.Exists(Path);
}
