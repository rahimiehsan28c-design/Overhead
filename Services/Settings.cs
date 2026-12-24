using Microsoft.Win32;
using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Overhead.Services;

public class GameProfile
{
    public string Name { get; set; } = "My game";
    public string LauncherPath { get; set; } = "";
    public string Arguments { get; set; } = "";
    public string GameProcessName { get; set; } = "";
    public List<string> CloseApps { get; set; } = new() { "chrome", "msedge", "Discord", "Spotify", "wallpaper64", "wallpaper32" };
    public List<string> ProtectApps { get; set; } = new();
    public int LaunchDelaySec { get; set; } = 3;
    public bool MinimizeToTray { get; set; } = true;
    public bool LowOverheadMode { get; set; } = true;
    public bool RestoreAfterExit { get; set; }

    [JsonIgnore] public string CloseAppsText { get => string.Join(", ", CloseApps); set => CloseApps = AppSettings.Split(value); }
    [JsonIgnore] public string ProtectAppsText { get => string.Join(", ", ProtectApps); set => ProtectApps = AppSettings.Split(value); }
    public override string ToString() => Name;
}

public class AppSettings
{
    public int PollingMs { get; set; } = 1000;
    public int HistoryMinutes { get; set; } = 5;
    public float CpuTempWarn { get; set; } = 85;
    public float GpuTempWarn { get; set; } = 83;
    public float VramWarnPct { get; set; } = 90;
    public float CpuWarnPct { get; set; } = 90;
    public bool StartWithWindows { get; set; }
    public bool MinimizeToTray { get; set; } = true;
    public bool AutoLog { get; set; }
    public string CsvDir { get; set; } = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "Overhead");
    public string Accent { get; set; } = "#00BCD4";
    public int MinVramMb { get; set; }
    public bool EnableCpuSensors { get; set; } = true;
    public bool EnableGpuSensors { get; set; } = true;
    public string Hotkey { get; set; } = "Ctrl+Shift+O";
    public bool AlwaysOnTop { get; set; }
    public string OverlayHotkey { get; set; } = "Ctrl+Shift+P";
    public double? OverlayLeft { get; set; }
    public double? OverlayTop { get; set; }
    public bool OverlayOnGameStart { get; set; }
    public double? WinLeft { get; set; }
    public double? WinTop { get; set; }
    public double WinWidth { get; set; } = 1280;
    public double WinHeight { get; set; } = 860;
    public bool WinMaximized { get; set; }
    public string PresentMonPath { get; set; } = "";
    public bool AutoFrameCapture { get; set; } = true;
    public List<string> ChecklistDone { get; set; } = new();
    public List<string> ProtectedApps { get; set; } = new();
    public List<string> AllowApps { get; set; } = new();
    public ObservableCollection<GameProfile> Profiles { get; set; } = new() { new GameProfile() };
    public int SelectedProfile { get; set; }

    [JsonIgnore] public string ProtectedAppsText { get => string.Join(", ", ProtectedApps); set => ProtectedApps = Split(value); }
    [JsonIgnore] public string AllowAppsText { get => string.Join(", ", AllowApps); set => AllowApps = Split(value); }

    public static List<string> Split(string s) =>
        s.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
         .Select(x => x.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? x[..^4] : x).ToList();

    public static string DefaultPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Overhead", "settings.json");
    private static readonly JsonSerializerOptions Json = new() { WriteIndented = true };

    public static AppSettings Load(string? path = null)
    {
        try
        {
            var s = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path ?? DefaultPath));
            if (s != null) { if (s.Profiles.Count == 0) s.Profiles.Add(new GameProfile()); return s; }
        }
        catch { }
        return new AppSettings();
    }

    public void Save(string? path = null)
    {
        path ??= DefaultPath;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
    }

    /// <summary>Only touched when the user changes the setting (HKCU, no admin).</summary>
    public void ApplyStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run", true);
        if (key == null) return;
        if (StartWithWindows) key.SetValue("Overhead", $"\"{Environment.ProcessPath}\"");
        else if (key.GetValue("Overhead") != null) key.DeleteValue("Overhead");
    }
}
