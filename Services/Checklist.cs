using CommunityToolkit.Mvvm.ComponentModel;
using Microsoft.Win32;
using System.Diagnostics;
using System.IO;
using System.Management;

namespace Overhead.Services;

public enum CheckState { Pass, Warn, Info, Manual }

public partial class CheckItem : ObservableObject
{
    public string Id { get; init; } = "";
    public string Title { get; init; } = "";
    public string Detail { get; init; } = "";
    public string Fix { get; init; } = "";
    public CheckState State { get; init; }
    public bool IsManual => State == CheckState.Manual;
    [ObservableProperty] private bool _done;
}

/// <summary>Read-only system checks. Nothing here changes any setting; it only reports and explains.</summary>
public static class Checklist
{
    public record Dimm(uint RatedMts, uint ConfiguredMts, uint SmbiosType, string Locator);

    /// <summary>Pure logic for tests. DDR5 = SMBIOS type 34; JEDEC baseline 4800 MT/s.</summary>
    public static (CheckState, string) EvaluateXmp(IReadOnlyList<Dimm> d)
    {
        if (d.Count == 0) return (CheckState.Info, "Memory speed could not be read.");
        var cfg = d.Min(x => x.ConfiguredMts);
        bool ddr5 = d.All(x => x.SmbiosType == 34);
        uint jedec = ddr5 ? 4800u : 3200u;
        return cfg > jedec
            ? (CheckState.Pass, $"Memory running at {cfg} MT/s (above JEDEC {jedec}) — XMP/EXPO appears enabled.")
            : (CheckState.Warn, $"Memory running at {cfg} MT/s, the JEDEC default — XMP looks disabled.");
    }

    public static (CheckState, string) EvaluateChannels(IReadOnlyList<Dimm> d) =>
        d.Count >= 2 ? (CheckState.Pass, $"{d.Count} modules installed ({string.Join(", ", d.Select(x => x.Locator))}).")
                     : (CheckState.Warn, $"{d.Count} module(s) detected — single channel roughly halves memory bandwidth.");

    public static List<CheckItem> Run(NvmlService nvml, IEnumerable<string> done)
    {
        var doneSet = new HashSet<string>(done);
        var l = new List<CheckItem>();
        void Add(string id, string title, (CheckState s, string d) r, string fix) =>
            l.Add(new CheckItem { Id = id, Title = title, State = r.s, Detail = r.d, Fix = r.s == CheckState.Pass ? "" : fix, Done = doneSet.Contains(id) });

        var dimms = ReadDimms();
        Add("xmp", "XMP enabled", EvaluateXmp(dimms), "BIOS (Del at boot) › OC › Extreme Memory Profile (X.M.P) › Profile 1. Then test stability (e.g. TestMem5 / OCCT memory) before gaming.");
        Add("dual", "Dual-channel memory", EvaluateChannels(dimms), "Install modules in slots A2 and B2 (see motherboard manual).");

        var bar = nvml.Bar1Mb();
        Add("rebar", "Resizable BAR", bar is double b ? (b > 256 ? (CheckState.Pass, $"BAR1 aperture {b:N0} MB — Resizable BAR active.")
                                                                 : (CheckState.Warn, $"BAR1 aperture {b:N0} MB — Resizable BAR is off."))
                                     : (CheckState.Info, "Could not read BAR1 size (NVML unavailable)."),
            "BIOS › Settings › Advanced › PCI Subsystem › Above 4G memory/Crypto Currency mining = Enabled and Re-Size BAR Support = Enabled. CSM must be off. Whether a game uses it depends on NVIDIA's driver profile.");

        var hags = Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode", null) as int?;
        Add("hags", "Hardware-accelerated GPU scheduling", hags == 2 ? (CheckState.Pass, "On.") : (CheckState.Warn, "Off — DLSS Frame Generation requires it."),
            "Settings › System › Display › Graphics › Change default graphics settings › Hardware-accelerated GPU scheduling = On, then reboot.");

        var gm = Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\GameBar", "AutoGameModeEnabled", null) as int?;
        Add("gamemode", "Windows Game Mode", gm == 0 ? (CheckState.Warn, "Off.") : (CheckState.Pass, "On (default)."), "Settings › Gaming › Game Mode = On.");

        var pcie = nvml.MaxPcie();
        Add("pcie", "GPU PCIe link", pcie is { } p ? (p.gen >= 4 && p.width >= 16 ? (CheckState.Pass, $"Gen{p.gen} x{p.width} capable.")
                                                                               : (CheckState.Warn, $"Max link Gen{p.gen} x{p.width} — expected Gen4 x16."))
                                     : (CheckState.Info, "Unavailable."),
            "Make sure the GPU is in the top (CPU-attached) PCIe x16 slot and PCIe is not forced to Gen3 in BIOS. Idle downclocking to Gen1 is normal; check the Dashboard under load.");

        var drv = nvml.DriverVersion();
        Add("driver", "NVIDIA driver", (CheckState.Info, drv != null ? $"Version {drv}. Use a recent Game Ready driver for new releases." : "Unavailable."), "");

        Add("power", "Windows power plan", (CheckState.Info, PowerPlan()), "Balanced is fine for 12th-gen Intel; High performance can raise idle power with little FPS gain.");

        var sys = new DriveInfo(Path.GetPathRoot(Environment.SystemDirectory)!);
        double free = sys.TotalFreeSpace / (double)sys.TotalSize;
        Add("disk", "System drive free space", free >= 0.15 ? (CheckState.Pass, $"{free:P0} free.") : (CheckState.Warn, $"Only {free:P0} free — shader cache and pagefile need room."),
            "Free up space; keep ≥15% free on the SSD.");

        var overlayNames = new[] { "GameBar", "Discord", "Overwolf", "RTSS", "MSIAfterburner", "NVIDIA Overlay", "steamwebhelper" };
        var running = Process.GetProcesses().Select(x => { using (x) return x.ProcessName; }).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var ov = overlayNames.Where(running.Contains).ToList();
        Add("overlays", "Overlays running", ov.Count == 0 ? (CheckState.Pass, "None detected.") : (CheckState.Info, string.Join(", ", ov) + " — each overlay costs some CPU/VRAM; keep only the one you use."),
            "Disable unused in-game overlays (Discord, Steam, Xbox Game Bar, GeForce Experience/NVIDIA app).");

        foreach (var (id, title, fix) in new[]
        {
            ("bios", "BIOS up to date", "MSI MAG B760M Mortar WiFi II: install the latest BIOS from MSI (improves memory compatibility and microcode)."),
            ("memtest", "XMP stability tested", "Run TestMem5 (anta777 extreme) or OCCT memory for 30+ min. Crashes in-game are often unstable memory."),
            ("nvme", "Game installed on the NVMe SSD", "Reduces streaming stutter in open-world games."),
            ("nvcp", "NVIDIA Control Panel per-game settings", "Program settings › your game: Power management = Prefer maximum performance; Low Latency Mode = On (or Reflex in-game)."),
            ("dlss", "In-game upscaling set deliberately", "Native 1080p + Ray Reconstruction is very heavy on 8 GB. Compare DLSS Quality vs DLAA with the Performance-tab benchmark; DLSS 4 Quality is often visually close to native."),
            ("textures", "Texture quality fits 8 GB", "Watch the VRAM panel in game: if dedicated stays ≥95% and shared grows, drop texture quality one step — it's the cheapest visual sacrifice for VRAM."),
            ("gpucurve", "GPU undervolt / memory OC tested", "MSI Afterburner: try a curve undervolt (e.g. ~1900 MHz @ 0.875 V) and +500–1000 MHz memory, testing each step with the benchmark. GDDR6X has error correction: watch for FPS dropping, not just crashes."),
            ("cooling", "Fan curves configured", "BIOS Hardware Monitor: set CPU fan curve for the Assassin IV; ensure case airflow for the GPU."),
        })
            Add(id, title, (CheckState.Manual, ""), fix);
        return l;
    }

    private static List<Dimm> ReadDimms()
    {
        var l = new List<Dimm>();
        try
        {
            using var s = new ManagementObjectSearcher("SELECT Speed, ConfiguredClockSpeed, SMBIOSMemoryType, DeviceLocator FROM Win32_PhysicalMemory");
            foreach (ManagementObject o in s.Get())
                l.Add(new Dimm(Convert.ToUInt32(o["Speed"] ?? 0u), Convert.ToUInt32(o["ConfiguredClockSpeed"] ?? 0u),
                    Convert.ToUInt32(o["SMBIOSMemoryType"] ?? 0u), o["DeviceLocator"]?.ToString() ?? "?"));
        }
        catch { }
        return l;
    }

    private static string PowerPlan()
    {
        try
        {
            var p = Process.Start(new ProcessStartInfo("powercfg", "/getactivescheme") { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true })!;
            var o = p.StandardOutput.ReadToEnd(); p.WaitForExit(3000);
            int a = o.IndexOf('('), b = o.LastIndexOf(')');
            return a >= 0 && b > a ? o[(a + 1)..b] : o.Trim();
        }
        catch { return "Unavailable."; }
    }
}
