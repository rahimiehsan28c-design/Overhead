using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Win32;
using Overhead.Services;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Security.Principal;
using System.Text;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;

namespace Overhead.ViewModels;

public partial class MainViewModel : ObservableObject
{
    private readonly HardwareMonitorService _hw;
    private readonly NvmlService _nvml;
    private readonly GpuCounters _gpu;
    private readonly ProcessService _procs;
    private readonly List<Sample> _samples = new();
    private readonly Dictionary<ProcKey, ProcessEntry> _entries = new();
    private readonly StringBuilder _logBuffer = new();
    private PerformanceCounter? _pagefile;
    private CancellationTokenSource? _cts;
    private DateTime _sessionStart = DateTime.Now, _gameStart;
    private string? _logFile;
    private double? _procDedicatedSum;
    private int _tick;
    private bool _scanning;
    private readonly FrameService _frames = new();
    private readonly List<(DateTime t, float[] loads)> _threadHist = new();
    [ObservableProperty] private float[][] _threadHeat = Array.Empty<float[]>();
    [ObservableProperty] private string _shortVerdict = "No frame data";
    [ObservableProperty] private bool _overlayVisible;
    private DateTime? _benchStart;
    public static int[] BenchDurations { get; } = { 0, 30, 60, 90, 120 };
    [ObservableProperty] private int _benchDuration = 90;
    [ObservableProperty] private string _benchCountdown = "";
    public ObservableCollection<SpikeInfo> Spikes { get; } = new();

    public ObservableCollection<CheckItem> Checks { get; } = new();
    public ObservableCollection<BenchmarkResult> Benchmarks { get; } = new();
    [ObservableProperty] private string _frameStatus = "Not running";
    [ObservableProperty] private FrameSummary? _liveFrames;
    [ObservableProperty] private double[] _frameHistory = Array.Empty<double>();
    [ObservableProperty] private string _benchmarkName = "Baseline";
    [ObservableProperty] private bool _isRecording;
    [ObservableProperty] private string _frameVerdict = "Start frame capture while the game is running to get a CPU- vs GPU-bound verdict.";

    public AppSettings Settings { get; }
    public static int[] PollingOptions { get; } = { 500, 1000, 2000, 5000 };
    public static int[] HistoryOptions { get; } = { 1, 5, 15, 30 };
    public ObservableCollection<ProcessEntry> Processes { get; } = new();
    public ICollectionView ProcessView { get; }
    public ObservableCollection<ClosedApp> ClosedApps { get; } = new();
    public ObservableCollection<Stat> Stats { get; } = new();
    private readonly Dictionary<string, Stat> _stat = new();
    private readonly Dictionary<string, Stat> _game = new();
    private int _gameSamples, _gamePowerCap, _gameThermal;
    public bool UiVisible { get; set; } = true;
    public string AdminText { get; } = new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)
        ? "Running as administrator" : "Running as standard user — some CPU sensors may be unavailable";

    [ObservableProperty] private HardwareMetrics _metrics = new();
    [ObservableProperty] private string _statusMessage = "";
    [ObservableProperty] private bool _isMonitoring;
    [ObservableProperty] private string _sessionText = "";
    [ObservableProperty] private string _bottlenecks = "Collecting data…";
    [ObservableProperty] private string _comparisonText = "Run an optimization to see a before/after comparison.";
    [ObservableProperty] private string _sensorReport = "";
    [ObservableProperty] private string _recoverableText = "";
    [ObservableProperty] private string _ocText = "";
    [ObservableProperty] private double[] _cpuHistory = Array.Empty<double>();
    [ObservableProperty] private double[] _gpuHistory = Array.Empty<double>();
    [ObservableProperty] private double[] _vramHistory = Array.Empty<double>();
    [ObservableProperty] private double _vramHistoryMax = 8192;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _hideSystem = true;
    [ObservableProperty] private bool _selectedOnly;
    [ObservableProperty] private bool _groupByApp;
    [ObservableProperty] private int _minVramMb;
    [ObservableProperty] private GameProfile? _selectedProfile;
    [ObservableProperty] private bool _gameRunning;
    [ObservableProperty] private bool _isBusy;

    partial void OnSearchTextChanged(string value) => ProcessView.Refresh();
    partial void OnHideSystemChanged(bool value) => ProcessView.Refresh();
    partial void OnSelectedOnlyChanged(bool value) => ProcessView.Refresh();
    partial void OnMinVramMbChanged(int value) { Settings.MinVramMb = value; ProcessView.Refresh(); }
    partial void OnGroupByAppChanged(bool value)
    {
        ProcessView.GroupDescriptions.Clear();
        if (value) ProcessView.GroupDescriptions.Add(new PropertyGroupDescription(nameof(ProcessEntry.Name)));
    }
    partial void OnSelectedProfileChanged(GameProfile? value) => Settings.SelectedProfile = value == null ? 0 : Settings.Profiles.IndexOf(value);

    public MainViewModel(AppSettings settings, HardwareMonitorService hw, NvmlService nvml, GpuCounters gpu)
    {
        Settings = settings; _hw = hw; _nvml = nvml; _gpu = gpu; _procs = new ProcessService(gpu);
        _minVramMb = settings.MinVramMb;
        _selectedProfile = settings.Profiles[Math.Clamp(settings.SelectedProfile, 0, settings.Profiles.Count - 1)];
        ProcessView = CollectionViewSource.GetDefaultView(Processes);
        ProcessView.Filter = Filter;
        ProcessView.SortDescriptions.Add(new SortDescription(nameof(ProcessEntry.DedicatedMb), ListSortDirection.Descending));
        foreach (var (k, f) in new[] { ("CPU load %", "0.0"), ("CPU max thread %", "0"), ("CPU package °C", "0.0"), ("CPU max core clock MHz", "0"),
                     ("CPU package W", "0.0"), ("GPU load %", "0.0"), ("GPU core °C", "0.0"), ("GPU hot spot °C", "0.0"), ("GPU core clock MHz", "0"),
                     ("GPU memory clock MHz", "0"), ("GPU board W", "0.0"), ("GPU power % of limit", "0.0"), ("Dedicated VRAM MB", "0"),
                     ("Shared GPU memory MB", "0"), ("System RAM GB", "0.0") })
        { var s = new Stat(k, f); _stat[k] = s; Stats.Add(s); }
        foreach (var k in new[] { "CPU", "GPU", "VRAM", "RAM", "Shared" }) _game[k] = new Stat(k);
        try { _pagefile = new PerformanceCounter("Paging File", "% Usage", "_Total"); } catch { }
        StartMonitoring();
        _ = RefreshProcessesAsync();
        _ = RunChecklist();
        foreach (var b in BenchmarkStore.Load()) Benchmarks.Add(b);
    }

    private int Interval => GameRunning && SelectedProfile?.LowOverheadMode == true ? Math.Max(5000, Settings.PollingMs) : Settings.PollingMs;

    // ───────────── Monitoring ─────────────
    private void StartMonitoring()
    {
        _cts = new CancellationTokenSource();
        IsMonitoring = true;
        StatusMessage = "Monitoring active";
        _ = LoopAsync(_cts.Token);
    }

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            while (!ct.IsCancellationRequested)
            {
                var m = await Task.Run(BuildMetrics, ct);
                Record(m);
                TickBenchmark();
                if (UiVisible || OverlayVisible) { Metrics = m; UpdateUi(m); }
                if (_tick % 5 == 0) CheckGame();
                if (UiVisible && !GameRunning && _tick % Math.Max(1, 2000 / Settings.PollingMs) == 0) await RefreshProcessesAsync();
                _tick++;
                await Task.Delay(Interval, ct);
            }
        }
        catch (OperationCanceledException) { }
    }

    private HardwareMetrics BuildMetrics()
    {
        var m = _hw.GetMetrics();
        _nvml.Fill(m);
        if (_gpu.ReadAdapter() is { } a) { m.AdapterDedicatedMb = a.ded; m.SharedUsedMb = a.shared; }
        if (Native.Memory() is { } mem)
        {
            m.RamTotalGb = mem.total; m.RamAvailGb = mem.avail; m.CommitGb = mem.commit; m.CommitLimitGb = mem.limit; m.CacheGb = mem.cache;
            m.SharedMaxMb = mem.total * 1024 / 2; // Windows default shared GPU memory limit = half of RAM
        }
        try { m.PagefilePct = _pagefile?.NextValue(); } catch { }
        m.VramUsedMb ??= m.AdapterDedicatedMb;
        m.ProcDedicatedSumMb = _procDedicatedSum;
        return m;
    }

    private static double N(float? v) => v ?? double.NaN;
    private static double N(double? v) => v ?? double.NaN;

    private void Record(HardwareMetrics m)
    {
        var s = new Sample(DateTime.Now, N(m.CpuLoad), N(m.MaxThreadLoad), N(m.CpuTemp), N(m.CpuClockMax), N(m.CpuPower), N(m.GpuLoad),
            N(m.GpuTemp), N(m.GpuClock), N(m.GpuPower), N(m.VramUsedMb), N(m.VramTotalMb), N(m.SharedUsedMb), m.RamUsedGb, m.RamPct, m.Throttle);
        _samples.Add(s);
        _threadHist.Add((s.Time, m.ThreadLoadArr));
        var cutoff = DateTime.Now.AddMinutes(-30);
        int drop = 0; while (drop < _samples.Count && _samples[drop].Time < cutoff) drop++;
        if (drop > 0) _samples.RemoveRange(0, drop);
        drop = 0; while (drop < _threadHist.Count && _threadHist[drop].t < cutoff) drop++;
        if (drop > 0) _threadHist.RemoveRange(0, drop);

        double?[] vals = { m.CpuLoad, m.MaxThreadLoad, m.CpuTemp, m.CpuClockMax, m.CpuPower, m.GpuLoad, m.GpuTemp, m.GpuHotspot, m.GpuClock,
            m.GpuMemClock, m.GpuPower, m.PowerPct, m.VramUsedMb, m.SharedUsedMb, m.RamUsedGb };
        for (int i = 0; i < vals.Length; i++) Stats[i].Add(vals[i]);

        if (GameRunning)
        {
            _game["CPU"].Add(m.CpuLoad); _game["GPU"].Add(m.GpuLoad); _game["VRAM"].Add(m.VramUsedMb); _game["RAM"].Add(m.RamUsedGb); _game["Shared"].Add(m.SharedUsedMb);
            _gameSamples++; if ((m.Throttle & 0x4) != 0) _gamePowerCap++; if ((m.Throttle & 0x68) != 0) _gameThermal++;
        }

        if (Settings.AutoLog)
        {
            _logBuffer.AppendLine(s.ToCsv());
            if (_logBuffer.Length > 16384) FlushLog(); // batch writes, never per-sample
        }
    }

    private void FlushLog()
    {
        if (_logBuffer.Length == 0) return;
        try
        {
            Directory.CreateDirectory(Settings.CsvDir);
            _logFile ??= Path.Combine(Settings.CsvDir, $"session_{_sessionStart:yyyyMMdd_HHmmss}.csv");
            if (!File.Exists(_logFile)) File.WriteAllText(_logFile, Sample.CsvHeader + Environment.NewLine);
            File.AppendAllText(_logFile, _logBuffer.ToString());
        }
        catch { }
        _logBuffer.Clear();
    }

    private void UpdateUi(HardwareMetrics m)
    {
        TempColorConverter.Warn = Settings.CpuTempWarn;
        SessionText = $"Session {DateTime.Now - _sessionStart:hh\\:mm\\:ss} · {_samples.Count} samples · {(GameRunning ? "GAME MODE" : "")}";
        foreach (var s in Stats) s.Notify();
        var hist = _samples.Where(x => x.Time >= DateTime.Now.AddMinutes(-Settings.HistoryMinutes)).ToList();
        int step = Math.Max(1, hist.Count / 240);
        double[] Pick(Func<Sample, double> f) => hist.Where((_, i) => i % step == 0).Select(f).Select(v => double.IsNaN(v) ? 0 : v).ToArray();
        var th = _threadHist.Where(x => x.t >= DateTime.Now.AddMinutes(-Settings.HistoryMinutes) && x.loads.Length > 0).ToList();
        int tstep = Math.Max(1, th.Count / 150);
        // each column = max per thread over its bucket, so short spikes stay visible
        ThreadHeat = Enumerable.Range(0, (th.Count + tstep - 1) / tstep)
            .Select(b => { var g = th.Skip(b * tstep).Take(tstep).ToList(); return Enumerable.Range(0, g[0].loads.Length).Select(i => g.Max(x => i < x.loads.Length ? x.loads[i] : 0)).ToArray(); })
            .ToArray();
        CpuHistory = Pick(x => x.CpuLoad); GpuHistory = Pick(x => x.GpuLoad); VramHistory = Pick(x => x.VramUsed);
        VramHistoryMax = m.VramTotalMb ?? 8192;
        FrameStatus = _frames.Status;
        var recent = _frames.Since(DateTime.Now.AddSeconds(-10));
        LiveFrames = FrameSummary.From(recent);
        FrameHistory = recent.TakeLast(400).Select(f => f.FrameMs).ToArray();
        if (_tick % 5 == 0)
        {
            var win = _samples.Where(x => x.Time >= DateTime.Now.AddMinutes(-10)).ToList();
            var fs = FrameSummary.From(_frames.Since(DateTime.Now.AddMinutes(-2)));
            var findings = BottleneckAnalyzer.Analyze(win, Settings.CpuTempWarn, Settings.GpuTempWarn, fs);
            Bottlenecks = string.Join("\n\n", findings) + (fs == null ? "\n\nFrame telemetry: not capturing (Performance tab)." : "");
            if (fs != null) FrameVerdict = findings[0];
            var sp = SpikeAnalyzer.Explain(_frames.Since(DateTime.Now.AddMinutes(-2)), win);
            if (sp.Count != Spikes.Count || (sp.Count > 0 && sp[0].Time != Spikes[0].Time)) { Spikes.Clear(); foreach (var x in sp) Spikes.Add(x); }
            ShortVerdict = fs == null ? (_frames.Running ? "Waiting for frames…" : "Frame capture off") : findings[0].Split(" — ")[0];
            OcText = BuildOcText(m);
        }
        var warn = new List<string>();
        if (m.CpuTemp >= Settings.CpuTempWarn) warn.Add($"CPU {m.CpuTemp:0} °C");
        if (m.GpuTemp >= Settings.GpuTempWarn) warn.Add($"GPU {m.GpuTemp:0} °C");
        if (m.VramPct >= Settings.VramWarnPct) warn.Add($"VRAM {m.VramPct:0}%");
        if (m.CpuLoad >= Settings.CpuWarnPct) warn.Add($"CPU load {m.CpuLoad:0}%");
        if (!IsBusy) StatusMessage = warn.Count > 0 ? "⚠ " + string.Join(" · ", warn) : IsMonitoring ? "Monitoring active" : "Monitoring paused";
    }

    private static string BuildOcText(HardwareMetrics m)
    {
        var sb = new StringBuilder();
        if (m.CpuModel.Contains("12400"))
        {
            sb.AppendLine($"CPU reference (i5-12400F): base 2500 MHz, max turbo 4400 MHz (all-core ≈4000 MHz). Current max core: {m.CpuClockMax?.ToString("0") ?? "Unavailable"} MHz.");
            sb.AppendLine(m.CpuClockMax > 4450 ? "  → Above rated turbo: indicates BCLK overclocking (multiplier is locked on this CPU)."
                                               : "  → Within stock turbo behaviour.");
        }
        else sb.AppendLine($"CPU: max core {m.CpuClockMax?.ToString("0") ?? "Unavailable"} MHz. Compare with the rated max turbo for {m.CpuModel}; clocks above it indicate a manual (multiplier/BCLK) overclock.");
        if (m.GpuModel.Contains("3070 Ti"))
        {
            sb.AppendLine($"GPU reference (RTX 3070 Ti): base 1575 MHz, rated boost 1770 MHz, memory 19 Gbps. Current core: {m.GpuClock?.ToString("0") ?? "Unavailable"} MHz.");
            sb.AppendLine("  → GPU Boost normally runs above rated boost (often 1850–1950 MHz) when temperature and power allow. That alone is not a manual overclock.");
        }
        else sb.AppendLine($"GPU: core {m.GpuClock?.ToString("0") ?? "Unavailable"} MHz. Modern GPUs boost above their rated boost clock automatically when temperature and power allow; that alone is not a manual overclock.");
        sb.AppendLine("Core/memory clock offsets: Unavailable — NVML and LibreHardwareMonitor do not expose applied offsets. Check MSI Afterburner.");
        sb.Append($"Power: {m.GpuPower?.ToString("0") ?? "?"} W of {m.PowerLimitW?.ToString("0") ?? "?"} W limit ({m.PowerPct?.ToString("0") ?? "?"}%). Perf cap: {m.PerfCap}.");
        return sb.ToString();
    }

    [RelayCommand]
    private void ToggleMonitoring()
    {
        if (IsMonitoring) { _cts?.Cancel(); IsMonitoring = false; StatusMessage = "Monitoring paused"; }
        else StartMonitoring();
    }

    [RelayCommand]
    private void ResetSession()
    {
        FlushLog(); _logFile = null;
        _samples.Clear(); foreach (var s in Stats) { s.Reset(); s.Notify(); }
        _sessionStart = DateTime.Now;
        StatusMessage = "Session reset";
    }

    [RelayCommand]
    private void ExportCsv()
    {
        try
        {
            Directory.CreateDirectory(Settings.CsvDir);
            var path = Path.Combine(Settings.CsvDir, $"export_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllLines(path, _samples.Select(s => s.ToCsv()).Prepend(Sample.CsvHeader));
            StatusMessage = $"Exported {_samples.Count} samples to {path}";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Export failed"); }
    }

    [RelayCommand]
    private void LaunchAfterburner()
    {
        var path = new[] { Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.ProgramFiles }
            .Select(f => Path.Combine(Environment.GetFolderPath(f), "MSI Afterburner", "MSIAfterburner.exe")).FirstOrDefault(File.Exists);
        if (path == null) { MessageBox.Show("MSI Afterburner was not found in Program Files.", "Overhead"); return; }
        Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
    }

    // ───────────── Processes ─────────────
    private bool Filter(object o)
    {
        var e = (ProcessEntry)o;
        if (SelectedOnly && !e.IsSelected) return false;
        if (HideSystem && e.Safety == SafetyClass.Red) return false;
        if (MinVramMb > 0 && e.DedicatedMb < MinVramMb) return false;
        return SearchText.Length == 0 || e.Name.Contains(SearchText, StringComparison.OrdinalIgnoreCase);
    }

    [RelayCommand]
    private async Task RefreshProcessesAsync()
    {
        if (_scanning) return;
        _scanning = true;
        try
        {
            var data = await Task.Run(() => _procs.Scan(Settings, SelectedProfile));
            var seen = new HashSet<ProcKey>();
            foreach (var d in data)
            {
                seen.Add(d.Key);
                if (_entries.TryGetValue(d.Key, out var e)) e.Update(d); // in-place: no re-sort, selection kept
                else
                {
                    e = new ProcessEntry(d);
                    e.PropertyChanged += (_, a) => { if (a.PropertyName == nameof(ProcessEntry.IsSelected)) UpdateRecoverable(); };
                    _entries[d.Key] = e; Processes.Add(e);
                }
            }
            foreach (var k in _entries.Keys.Where(k => !seen.Contains(k)).ToList()) { Processes.Remove(_entries[k]); _entries.Remove(k); }
            _procDedicatedSum = _gpu.Available ? data.Sum(d => d.DedicatedMb) : null;
            UpdateRecoverable();
        }
        finally { _scanning = false; }
    }

    private void UpdateRecoverable()
    {
        var sel = Processes.Where(e => e.IsSelected).ToList();
        RecoverableText = sel.Count == 0 ? "No applications selected."
            : $"{sel.Count} process(es) selected — estimated recoverable: {sel.Sum(e => e.DedicatedMb):N0} MB dedicated VRAM, {sel.Sum(e => e.SharedMb):N0} MB shared, " +
              $"{sel.Sum(e => e.RamMb):N0} MB RAM (working set), {sel.Sum(e => e.CpuPct):0.0}% CPU. Per-process GPU memory is a Windows estimate; shared allocations may be counted in more than one process.";
    }

    [RelayCommand]
    private void SelectRecommended()
    {
        var close = new HashSet<string>(SelectedProfile?.CloseApps ?? new(), StringComparer.OrdinalIgnoreCase);
        foreach (var e in Processes) if (e.CanSelect && (e.Safety == SafetyClass.Green || close.Contains(e.Name))) e.IsSelected = true;
    }

    [RelayCommand] private void DeselectAll() { foreach (var e in Processes) e.IsSelected = false; }

    private ResourceSnapshot Snapshot()
    {
        var recent = _samples.TakeLast(3).ToList();
        var last = recent.LastOrDefault();
        return new(last?.VramUsed ?? 0, last?.SharedUsed ?? 0, last?.RamUsedGb ?? 0, recent.Count > 0 ? recent.Average(s => double.IsNaN(s.CpuLoad) ? 0 : s.CpuLoad) : 0);
    }

    [RelayCommand] private Task OptimizeSelected() => OptimizeAsync(true);

    private async Task<bool> OptimizeAsync(bool warnIfEmpty)
    {
        var sel = Processes.Where(e => e.IsSelected && e.CanSelect).ToList();
        if (sel.Count == 0) { if (warnIfEmpty) MessageBox.Show("No processes selected.", "Overhead"); return true; }
        var lines = sel.GroupBy(e => e.Name).Select(g => $"  • {g.Key} ×{g.Count()} — VRAM {g.Sum(x => x.DedicatedMb):N0} MB, RAM {g.Sum(x => x.RamMb):N0} MB, CPU {g.Sum(x => x.CpuPct):0.0}%");
        if (MessageBox.Show($"Close these applications?\n\n{string.Join("\n", lines)}\n\nA graceful close is requested first. Unsaved work may be lost.",
                "Confirm optimization", MessageBoxButton.OKCancel, MessageBoxImage.Warning) != MessageBoxResult.OK) return false;

        IsBusy = true;
        var before = Snapshot();
        StatusMessage = "Requesting graceful shutdown…";
        var refused = await ProcessService.CloseGracefullyAsync(sel);
        foreach (var g in refused.GroupBy(e => e.Name))
            if (MessageBox.Show($"{g.Key} did not exit after a graceful close request.\n\nForce close it? Unsaved work WILL be lost.", "Force close?",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) == MessageBoxResult.Yes)
                await ProcessService.ForceCloseAsync(g);

        var closed = sel.Where(e => !ProcessService.IsSameProcessAlive(e)).ToList();
        foreach (var g in closed.GroupBy(e => e.Path ?? e.Name, StringComparer.OrdinalIgnoreCase))
            if (!ClosedApps.Any(c => string.Equals(c.Path, g.First().Path, StringComparison.OrdinalIgnoreCase)))
                ClosedApps.Add(new ClosedApp(DateTime.Now, g.First().Name, g.First().Path));

        StatusMessage = $"Closed {closed.Count}/{sel.Count} — waiting for resources to stabilize…";
        await Task.Delay(Math.Max(3000, Settings.PollingMs * 3));
        ComparisonText = ResourceSnapshot.Compare(before, Snapshot()) + $"\n\nVerified exited: {closed.Count} of {sel.Count} processes. Still running: {sel.Count - closed.Count}.";
        IsBusy = false;
        StatusMessage = $"Optimization complete: {closed.Count} process(es) closed";
        await RefreshProcessesAsync();
        return true;
    }

    [RelayCommand]
    private async Task OptimizeAndLaunch()
    {
        var p = SelectedProfile;
        if (p == null) return;
        if (!File.Exists(p.LauncherPath)) { BrowseLauncher(); if (!File.Exists(p.LauncherPath)) return; }
        if (!await OptimizeAsync(false)) return;
        var pidsBefore = Process.GetProcesses().Select(x => { using (x) return x.Id; }).ToHashSet();
        if (p.LaunchDelaySec > 0) { StatusMessage = $"Launching in {p.LaunchDelaySec} s…"; await Task.Delay(p.LaunchDelaySec * 1000); }
        try
        {
            Process.Start(new ProcessStartInfo(p.LauncherPath, p.Arguments) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(p.LauncherPath) });
            StatusMessage = $"Launched {Path.GetFileName(p.LauncherPath)}; watching for '{p.GameProcessName}'";
            if (string.IsNullOrWhiteSpace(p.GameProcessName)) { _ = AutoDetectAfterLaunchAsync(p, pidsBefore); return; }
            if (p.MinimizeToTray) App.HideToTray();
        }
        catch (Exception ex) { MessageBox.Show($"Could not launch:\n{ex.Message}", "Overhead"); }
    }

    /// <summary>After launch, watches up to 3 minutes for a new process that takes significant VRAM.</summary>
    private async Task AutoDetectAfterLaunchAsync(GameProfile p, HashSet<int> pidsBefore)
    {
        var launcher = Path.GetFileNameWithoutExtension(p.LauncherPath);
        for (int i = 0; i < 36; i++)
        {
            StatusMessage = $"Detecting game process… ({(36 - i) * 5}s left)";
            await Task.Delay(5000);
            var hit = ProcessService.PickGame(await Task.Run(() => _procs.Scan(Settings, p)), pidsBefore, launcher);
            if (hit != null) { OfferGame(p, hit); return; }
        }
        StatusMessage = "No game process detected — use 'Detect running game' in Settings once the game is running.";
    }

    [RelayCommand]
    private async Task DetectGame()
    {
        if (SelectedProfile == null) return;
        var hit = ProcessService.PickGame(await Task.Run(() => _procs.Scan(Settings, SelectedProfile)), null, null);
        if (hit == null) MessageBox.Show("No running game found (looking for an app using ≥300 MB of dedicated VRAM). Start the game and try again.", "Overhead");
        else OfferGame(SelectedProfile, hit);
    }

    private void OfferGame(GameProfile p, ProcData hit)
    {
        if (MessageBox.Show($"Detected game: {hit.Name}.exe\n{hit.Path}\nUsing {hit.DedicatedMb:N0} MB dedicated VRAM.\n\nSave as the game process for '{p.Name}'?",
                "Game detected", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
        p.GameProcessName = hit.Name;
        if (p.Name is "My game" or "" || p.Name.StartsWith("Profile ")) p.Name = hit.Name;
        var sel = SelectedProfile; SelectedProfile = null; SelectedProfile = sel; // refresh bindings
        try { Settings.Save(); } catch { }
        StatusMessage = $"Game process set to {hit.Name}";
        CheckGame();
    }

    [RelayCommand]
    private void RestoreClosedApps()
    {
        var eligible = ClosedApps.Where(c => c.CanRestore).ToList();
        if (eligible.Count == 0) { MessageBox.Show("No closed applications can be restored.", "Overhead"); return; }
        if (MessageBox.Show($"Reopen {eligible.Count} application(s)?\n\n{string.Join("\n", eligible.Select(c => "  • " + c.Name))}\n\n" +
                "Applications start fresh: unsaved documents, tabs and previous state are not guaranteed to return.",
                "Restore closed apps", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        RestoreApps(eligible);
    }

    private void RestoreApps(List<ClosedApp> apps)
    {
        foreach (var c in apps)
        {
            try { Process.Start(new ProcessStartInfo(c.Path!) { UseShellExecute = true }); ClosedApps.Remove(c); } catch { }
        }
        StatusMessage = $"Restored {apps.Count - apps.Count(ClosedApps.Contains)} application(s)";
    }

    // ───────────── Game mode ─────────────
    private void CheckGame()
    {
        var p = SelectedProfile;
        if (p == null || string.IsNullOrWhiteSpace(p.GameProcessName)) return;
        var procs = Process.GetProcessesByName(p.GameProcessName);
        bool running = procs.Length > 0;
        foreach (var x in procs) x.Dispose();
        if (running && !GameRunning)
        {
            GameRunning = true; _gameStart = DateTime.Now; _gameSamples = _gamePowerCap = _gameThermal = 0;
            foreach (var s in _game.Values) s.Reset();
            if (p.MinimizeToTray) App.HideToTray();
            if (Settings.AutoFrameCapture && File.Exists(Settings.PresentMonPath) && !_frames.Running) _frames.Start(Settings.PresentMonPath, p.GameProcessName);
            if (Settings.OverlayOnGameStart) App.SetOverlay(true);
        }
        else if (!running && GameRunning)
        {
            GameRunning = false;
            if (IsRecording) ToggleBenchmark();
            _frames.Stop();
            var gf = FrameSummary.From(_frames.Since(_gameStart));
            App.ShowFromTray();
            double Pct(int n) => _gameSamples > 0 ? n * 100.0 / _gameSamples : 0;
            var sh = _samples.Where(s => s.Time >= _gameStart && !double.IsNaN(s.SharedUsed)).ToList();
            MessageBox.Show($"Game session summary — {p.Name}\n\nDuration: {DateTime.Now - _gameStart:hh\\:mm\\:ss}\n" +
                $"Peak CPU load: {_game["CPU"].MaxText}% (avg {_game["CPU"].Avg}%)\nPeak GPU load: {_game["GPU"].MaxText}% (avg {_game["GPU"].Avg}%)\n" +
                $"Peak dedicated VRAM: {_game["VRAM"].MaxText} MB\nPeak shared GPU memory: {_game["Shared"].MaxText} MB" +
                (sh.Count > 1 ? $" (net change {sh[^1].SharedUsed - sh[0].SharedUsed:+0;-0} MB)" : "") +
                (gf != null ? $"\nAvg FPS: {gf.AvgFps:0.0} · 1% low: {gf.Low1Fps:0.0}" + (gf.RenderedFps is double rf ? $" · rendered: {rf:0.0}" : "") +
                    (gf.GpuBoundFrac is double gbf ? $" · GPU-bound frames: {gbf:P0}" : "") : "") +
                $"\nPeak RAM: {_game["RAM"].MaxText} GB\nGPU power-capped: {Pct(_gamePowerCap):0}% of samples\nGPU thermal/HW slowdown: {Pct(_gameThermal):0}% of samples",
                "Overhead — session summary");
            if (p.RestoreAfterExit) RestoreApps(ClosedApps.Where(c => c.CanRestore).ToList());
        }
    }

    // ───────────── Settings ─────────────
    [RelayCommand]
    private void BrowseLauncher()
    {
        if (SelectedProfile == null) return;
        var dlg = new OpenFileDialog { Filter = "Executables (*.exe)|*.exe", Title = "Select launcher executable" };
        if (dlg.ShowDialog() == true) { SelectedProfile.LauncherPath = dlg.FileName; OnPropertyChanged(nameof(SelectedProfile)); var p = SelectedProfile; SelectedProfile = null; SelectedProfile = p; }
    }

    [RelayCommand]
    private void BrowseCsvDir()
    {
        var dlg = new OpenFolderDialog { InitialDirectory = Settings.CsvDir };
        if (dlg.ShowDialog() == true) { Settings.CsvDir = dlg.FolderName; OnPropertyChanged(nameof(Settings)); }
    }

    [RelayCommand]
    private void AddProfile()
    {
        var p = new GameProfile { Name = $"Profile {Settings.Profiles.Count + 1}", GameProcessName = "", CloseApps = new(), ProtectApps = new() };
        Settings.Profiles.Add(p); SelectedProfile = p;
    }

    [RelayCommand]
    private void RemoveProfile()
    {
        if (SelectedProfile == null || Settings.Profiles.Count <= 1) return;
        Settings.Profiles.Remove(SelectedProfile); SelectedProfile = Settings.Profiles[0];
    }

    [RelayCommand]
    private void SaveSettings()
    {
        try
        {
            Settings.Save();
            Settings.ApplyStartup();
            ApplyAccent(Settings.Accent);
            OnPropertyChanged(nameof(Settings)); // refresh Topmost etc.
            var hk = App.ApplyHotkey();
            StatusMessage = hk ?? $"Settings saved · {Settings.Hotkey} shows/hides Overhead";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Could not save settings"); }
    }

    [RelayCommand]
    private void ResetDefaults()
    {
        if (MessageBox.Show("Reset all settings and profiles to defaults? Takes effect after restart.", "Overhead", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        new AppSettings().Save();
        StatusMessage = "Defaults saved — restart Overhead to apply";
    }

    public static void ApplyAccent(string hex)
    {
        try { Application.Current.Resources["AccentColor"] = new SolidColorBrush((Color)ColorConverter.ConvertFromString(hex)); } catch { }
    }

    [RelayCommand]
    private void RefreshDiagnostics()
    {
        var sb = new StringBuilder();
        sb.AppendLine(AdminText);
        sb.AppendLine($"NVML (nvml.dll): {(_nvml.IsAvailable ? "available" : "UNAVAILABLE — NVIDIA telemetry (power limit, perf cap, PCIe, fan %) disabled")}");
        sb.AppendLine($"Windows GPU performance counters: {(_gpu.Available ? "available" : "UNAVAILABLE — per-process GPU memory disabled")}");
        sb.AppendLine($"Pagefile counter: {(_pagefile != null ? "available" : "unavailable")}");
        sb.AppendLine("PresentMon frame telemetry: not integrated");
        sb.AppendLine("CPU thermal/power-limit throttle flags, PL1/PL2, memory timings, GPU voltage, GPU clock offsets: not exposed by the libraries used → shown as Unavailable");
        sb.AppendLine();
        sb.Append(_hw.Report());
        SensorReport = sb.ToString();
    }

    [RelayCommand]
    private void RestartElevated()
    {
        try { Process.Start(new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" }); App.ExitApp(); }
        catch { /* user cancelled UAC */ }
    }

    // ───────────── Frames / benchmarks / checklist ─────────────
    [RelayCommand]
    private void StartFrames()
    {
        var name = SelectedProfile?.GameProcessName;
        if (string.IsNullOrWhiteSpace(name)) { MessageBox.Show("Set the game process name in the profile first.", "Overhead"); return; }
        if (!File.Exists(Settings.PresentMonPath)) BrowsePresentMon();
        _frames.Start(Settings.PresentMonPath, name);
        FrameStatus = _frames.Status;
    }

    [RelayCommand] private void ToggleOverlay() => App.ToggleOverlay();

    [RelayCommand] private void StopFrames() { _frames.Stop(); FrameStatus = _frames.Status; }

    [RelayCommand]
    private void BrowsePresentMon()
    {
        var dlg = new OpenFileDialog { Filter = "PresentMon (*.exe)|*.exe", Title = "Select PresentMon 2.x console executable" };
        if (dlg.ShowDialog() == true) { Settings.PresentMonPath = dlg.FileName; OnPropertyChanged(nameof(Settings)); try { Settings.Save(); } catch { } }
    }

    [RelayCommand]
    private void ToggleBenchmark()
    {
        if (!IsRecording)
        {
            if (!_frames.Running) { MessageBox.Show("Start frame capture first (game must be running).", "Overhead"); return; }
            _benchStart = DateTime.Now; IsRecording = true;
            StatusMessage = $"Recording benchmark '{BenchmarkName}'" + (BenchDuration > 0 ? $" for {BenchDuration}s…" : "… press again to stop");
            return;
        }
        IsRecording = false; BenchCountdown = "";
        var start = _benchStart ?? DateTime.Now;
        var s = FrameSummary.From(_frames.Since(start));
        if (s == null) { StatusMessage = "Benchmark too short (need ≥20 frames)"; return; }
        var w = _samples.Where(x => x.Time >= start).ToList();
        double? Avg(Func<Sample, double> f) => w.Select(f).Where(v => !double.IsNaN(v)).DefaultIfEmpty(double.NaN).Average() is var a && !double.IsNaN(a) ? a : null;
        var b = new BenchmarkResult(BenchmarkName, DateTime.Now, s, Avg(x => x.CpuTemp), Avg(x => x.GpuTemp),
            w.Select(x => x.VramUsed).Where(v => !double.IsNaN(v)).DefaultIfEmpty(0).Max());
        if (Benchmarks.Count > 0)
        {
            var bl = Benchmarks[0].S;
            double dA = (s.AvgFps / bl.AvgFps - 1) * 100, dL = (s.Low1Fps / bl.Low1Fps - 1) * 100;
            b = b with { Delta = $"{dA:+0.0;-0.0}% avg, {dL:+0.0;-0.0}% 1% low" + (Math.Abs(dA) < 3 ? " (within ~3% run-to-run noise)" : "") };
        }
        Benchmarks.Add(b);
        BenchmarkStore.Save(Benchmarks);
        StatusMessage = $"Benchmark '{BenchmarkName}': {s.AvgFps:0.0} FPS avg, {s.Low1Fps:0.0} 1% low over {s.Seconds:0}s";
    }

    [RelayCommand]
    private void ClearBenchmarks()
    {
        if (Benchmarks.Count > 0 && MessageBox.Show($"Delete all {Benchmarks.Count} saved benchmark runs?", "Overhead", MessageBoxButton.OKCancel) != MessageBoxResult.OK) return;
        Benchmarks.Clear(); BenchmarkStore.Save(Benchmarks);
    }

    [RelayCommand]
    private void ExportBenchmarks()
    {
        try
        {
            Directory.CreateDirectory(Settings.CsvDir);
            var path = Path.Combine(Settings.CsvDir, $"benchmarks_{DateTime.Now:yyyyMMdd_HHmmss}.csv");
            File.WriteAllLines(path, Benchmarks.Select(b => string.Join(",", $"\"{b.Name}\"", b.Time.ToString("o"), b.Fps, b.Low, b.Rendered, b.GpuBound, b.S.Spikes, $"{b.S.Seconds:0}", $"\"{b.Delta}\""))
                .Prepend("name,time,avg_fps,low1_fps,rendered_fps,gpu_bound,spikes,seconds,vs_baseline"));
            StatusMessage = $"Exported {Benchmarks.Count} runs to {path}";
        }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Export failed"); }
    }

    private void TickBenchmark()
    {
        if (!IsRecording || BenchDuration <= 0 || _benchStart is not DateTime st) return;
        var left = BenchDuration - (DateTime.Now - st).TotalSeconds;
        BenchCountdown = left > 0 ? $"{left:0}s left" : "";
        if (left <= 0) ToggleBenchmark();
    }

    [RelayCommand]
    private async Task RunChecklist()
    {
        StatusMessage = "Running setup checks…";
        var items = await Task.Run(() => Checklist.Run(_nvml, Settings.ChecklistDone));
        Checks.Clear();
        foreach (var c in items)
        {
            c.PropertyChanged += (_, a) =>
            {
                if (a.PropertyName != nameof(CheckItem.Done)) return;
                Settings.ChecklistDone.Remove(c.Id); if (c.Done) Settings.ChecklistDone.Add(c.Id);
                try { Settings.Save(); } catch { }
            };
            Checks.Add(c);
        }
        StatusMessage = $"Checks: {items.Count(i => i.State == CheckState.Pass)} pass, {items.Count(i => i.State == CheckState.Warn)} need attention";
    }

    public void Shutdown()
    {
        _frames.Dispose();
        _cts?.Cancel();
        FlushLog();
        try { Settings.Save(); } catch { }
    }
}
