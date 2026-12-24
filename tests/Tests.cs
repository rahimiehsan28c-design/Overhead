using Overhead.Services;
using System.IO;
using Xunit;

namespace Overhead.Tests;

public class ClassifierTests
{
    private static readonly string[] None = Array.Empty<string>();
    private const string UserApp = @"C:\Program Files\Google\Chrome\Application\chrome.exe";

    private static SafetyClass C(string name, string? path = UserApp, int session = 1, bool critical = false,
        string[]? protect = null, string[]? close = null, string[]? games = null) =>
        ProcessClassifier.Classify(name, path, session, critical, protect ?? None, close ?? None, games ?? None).safety;

    [Fact] public void Browser_IsGreen() => Assert.Equal(SafetyClass.Green, C("chrome"));
    [Fact] public void Unknown_IsYellow() => Assert.Equal(SafetyClass.Yellow, C("someapp", @"C:\Apps\someapp.exe"));
    [Fact] public void Critical_IsRed_EvenIfAllowlisted() => Assert.Equal(SafetyClass.Red, C("chrome", critical: true, close: new[] { "chrome" }));
    [Fact] public void Session0_IsRed() => Assert.Equal(SafetyClass.Red, C("chrome", session: 0));
    [Fact] public void UnverifiablePath_IsRed() => Assert.Equal(SafetyClass.Red, C("chrome", path: null));
    [Fact] public void WindowsDir_IsRed() => Assert.Equal(SafetyClass.Red, C("notepad", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "notepad.exe")));
    [Fact] public void NvidiaPath_IsRed() => Assert.Equal(SafetyClass.Red, C("foo", @"C:\Program Files\NVIDIA Corporation\foo.exe"));
    [Fact] public void Explorer_IsRed_ByName() => Assert.Equal(SafetyClass.Red, C("explorer", @"C:\elsewhere\explorer.exe"));
    [Fact] public void Self_IsRed() => Assert.Equal(SafetyClass.Red, C("Overhead", @"C:\Tools\Overhead.exe"));
    [Fact] public void Game_IsRed() => Assert.Equal(SafetyClass.Red, C("GTA6", @"D:\Games\GTA6.exe", games: new[] { "GTA6" }));
    [Fact] public void Protected_BeatsAllowlist() => Assert.Equal(SafetyClass.Red, C("chrome", protect: new[] { "Chrome" }, close: new[] { "chrome" }));
    [Fact] public void Allowlist_MakesUnknownGreen() => Assert.Equal(SafetyClass.Green, C("myapp", @"C:\Apps\myapp.exe", close: new[] { "MYAPP" }));
}

public class ResourceTests
{
    [Fact]
    public void Compare_ComputesRecoveredAndAllowsNegative()
    {
        System.Globalization.CultureInfo.CurrentCulture = System.Globalization.CultureInfo.InvariantCulture;
        var text = ResourceSnapshot.Compare(new(1420, 180, 9.2, 8.4), new(690, 380, 5.8, 2.1));
        Assert.Contains("730 MB", text);   // VRAM recovered
        Assert.Contains("-200 MB", text);  // shared increased → negative
        Assert.Contains("3.4 GB", text);
        Assert.Contains("6.3 pp", text);
    }

    private static Sample S(int i, double vram, double shared, double gpu = 50, double thread = 40, ulong thr = 0) =>
        new(DateTime.Today.AddSeconds(i * 10), 20, thread, 60, 4000, 50, gpu, 65, 1900, 200, vram, 8192, shared, 12, 40, thr);

    [Fact]
    public void Analyzer_FlagsVramPressure_WithSharedGrowth()
    {
        var w = Enumerable.Range(0, 30).Select(i => S(i, 7900, 300 + i * 30)).ToList();
        Assert.Contains(BottleneckAnalyzer.Analyze(w, 85, 83), r => r.StartsWith("Possible VRAM pressure (confidence: high)"));
    }

    [Fact]
    public void Analyzer_FlagsPowerCap_AndCpuLimit()
    {
        var w = Enumerable.Range(0, 30).Select(i => S(i, 4000, 300, gpu: 60, thread: 98, thr: 0x4)).ToList();
        var r = BottleneckAnalyzer.Analyze(w, 85, 83);
        Assert.Contains(r, x => x.StartsWith("GPU power limited"));
        Assert.Contains(r, x => x.StartsWith("Possible CPU limitation"));
    }

    [Fact]
    public void Analyzer_NoFindings_WhenHealthy()
    {
        var w = Enumerable.Range(0, 30).Select(i => S(i, 3000, 300)).ToList();
        Assert.Single(BottleneckAnalyzer.Analyze(w, 85, 83), x => x.StartsWith("No sustained"));
    }

    [Fact]
    public void Throttle_Decodes() => Assert.Equal("Power cap, HW thermal", NvmlService.DecodeThrottle(0x4 | 0x40));
}

public class FrameTests
{
    private static List<Frame> Frames(int n, double ms, double gpu, bool? gen = null) =>
        Enumerable.Range(0, n).Select(_ => new Frame(DateTime.Now, ms, gpu, gen)).ToList();

    [Fact]
    public void Summary_AvgAndOnePercentLow()
    {
        var f = Frames(990, 33.3, 30);
        f.AddRange(Frames(10, 100, 30)); // 1% of frames are 100 ms
        var s = FrameSummary.From(f)!;
        Assert.Equal(10.0, s.Low1Fps, 1);
        Assert.InRange(s.AvgFps, 28, 30);
        Assert.Equal(10, s.Spikes);
    }

    [Fact]
    public void GpuBound_WhenBusyNearFrameTime()
    {
        var s = FrameSummary.From(Frames(100, 33, 32))!;
        Assert.Equal(1.0, s.GpuBoundFrac);
        Assert.StartsWith("GPU-bound", BottleneckAnalyzer.Analyze(new List<Sample>(), 85, 83, s)[0]);
    }

    [Fact]
    public void CpuBound_WhenGpuIdle()
    {
        var s = FrameSummary.From(Frames(100, 33, 15))!;
        Assert.Equal(0.0, s.GpuBoundFrac);
        Assert.StartsWith("CPU/engine-bound", BottleneckAnalyzer.Analyze(new List<Sample>(), 85, 83, s)[0]);
    }

    [Fact]
    public void RenderedFps_ExcludesGeneratedFrames()
    {
        var f = new List<Frame>();
        for (int i = 0; i < 100; i++) { f.Add(new(DateTime.Now, 10, 9, false)); f.Add(new(DateTime.Now, 10, null, true)); }
        var s = FrameSummary.From(f)!;
        Assert.Equal(100, s.AvgFps, 1);
        Assert.Equal(50, s.RenderedFps!.Value, 1);
    }

    [Fact]
    public void Summary_NullWhenTooFewFrames() => Assert.Null(FrameSummary.From(Frames(5, 33, 30)));
}

public class DetectionTests
{
    private static ProcData P(int pid, string name, double vram, string path = @"D:\Games\x.exe") =>
        new(new ProcKey(pid, 1), name, path, 500, vram, 0, 50, 10, 0, "Running", SafetyClass.Yellow, "");

    [Fact]
    public void PicksBiggestVramNonGame_Excluded()
    {
        var procs = new[] { P(1, "chrome", 2000), P(2, "Cyberpunk2077", 6500), P(3, "dwm", 900, @"C:\Windows\System32\dwm.exe"), P(4, "launcher", 400) };
        Assert.Equal("Cyberpunk2077", ProcessService.PickGame(procs, null, "launcher")!.Name);
    }

    [Fact]
    public void IgnoresPreexistingAndSmall()
    {
        var procs = new[] { P(1, "OldApp", 3000), P(2, "Tiny", 100) };
        Assert.Null(ProcessService.PickGame(procs, new HashSet<int> { 1 }, null));
    }
}

public class SpikeTests
{
    private static readonly DateTime T0 = DateTime.Today;
    private static Sample S(int sec, double shared) => new(T0.AddSeconds(sec), 20, 50, 60, 4000, 50, 80, 65, 1900, 200, 7000, 8192, shared, 12, 40, 0);

    private static List<Frame> Base() => Enumerable.Range(0, 60).Select(i => new Frame(T0.AddSeconds(i * 0.033), 33, 30, null)).ToList();

    [Fact]
    public void SharedJump_IsVramOverflow()
    {
        var f = Base(); f.Add(new Frame(T0.AddSeconds(2.5), 120, 40, null));
        var r = SpikeAnalyzer.Explain(f, new[] { S(1, 300), S(2, 300), S(3, 600) });
        Assert.StartsWith("VRAM overflow", r.Single().Cause);
    }

    [Fact]
    public void GpuIdle_IsCpuStall()
    {
        var f = Base(); f.Add(new Frame(T0.AddSeconds(2.5), 120, 20, null));
        Assert.StartsWith("CPU/engine stall", SpikeAnalyzer.Explain(f, new[] { S(2, 300), S(3, 300) }).Single().Cause);
    }

    [Fact]
    public void NoSpikes_WhenSteady() => Assert.Empty(SpikeAnalyzer.Explain(Base(), new[] { S(1, 300) }));
}

public class ChecklistTests
{
    [Fact] public void Xmp_Off_AtJedec4800() => Assert.Equal(CheckState.Warn, Checklist.EvaluateXmp(new[] { new Checklist.Dimm(6000, 4800, 34, "A2"), new Checklist.Dimm(6000, 4800, 34, "B2") }).Item1);
    [Fact] public void Xmp_On_At6000() => Assert.Equal(CheckState.Pass, Checklist.EvaluateXmp(new[] { new Checklist.Dimm(6000, 6000, 34, "A2") }).Item1);
    [Fact] public void SingleChannel_Warns() => Assert.Equal(CheckState.Warn, Checklist.EvaluateChannels(new[] { new Checklist.Dimm(6000, 6000, 34, "A2") }).Item1);
}

public class SettingsTests
{
    [Theory]
    [InlineData("Ctrl+Shift+O", true)]
    [InlineData("alt + F10", true)]
    [InlineData("Ctrl+Banana", false)]
    [InlineData("Hyper+O", false)]
    public void Hotkey_Parses(string g, bool ok) => Assert.Equal(ok, GlobalHotkey.TryParse(g, out _, out _));

    [Fact]
    public void RoundTrip_PreservesValues()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overhead_{Guid.NewGuid()}.json");
        var s = new AppSettings { PollingMs = 2000, AllowAppsText = "foo.exe, bar" };
        s.Profiles[0].LauncherPath = @"D:\VODKA\vodka.exe";
        s.Save(path);
        var l = AppSettings.Load(path);
        File.Delete(path);
        Assert.Equal(2000, l.PollingMs);
        Assert.Equal(new[] { "foo", "bar" }, l.AllowApps);
        Assert.Equal(@"D:\VODKA\vodka.exe", l.Profiles[0].LauncherPath);
    }

    [Fact]
    public void Load_Corrupt_FallsBackToDefaults()
    {
        var path = Path.Combine(Path.GetTempPath(), $"overhead_{Guid.NewGuid()}.json");
        File.WriteAllText(path, "{ not json");
        var l = AppSettings.Load(path);
        File.Delete(path);
        Assert.Equal(1000, l.PollingMs);
        Assert.Equal("My game", l.Profiles[0].Name);
    }

    [Fact] public void Defaults_StartWithWindowsOff() => Assert.False(new AppSettings().StartWithWindows);
}
