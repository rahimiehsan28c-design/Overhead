namespace Overhead.Services;

public enum SafetyClass { Green, Yellow, Red }

public static class ProcessClassifier
{
    private static readonly StringComparer Ci = StringComparer.OrdinalIgnoreCase;

    private static readonly HashSet<string> RedNames = new(Ci)
    {
        "System", "Idle", "Registry", "smss", "csrss", "wininit", "winlogon", "services", "lsass", "LsaIso", "svchost",
        "dwm", "explorer", "fontdrvhost", "sihost", "ctfmon", "audiodg", "spoolsv", "MsMpEng", "NisSrv",
        "SecurityHealthService", "SecurityHealthSystray", "MpDefenderCoreService", "nvcontainer", "NVDisplay.Container",
        "Memory Compression", "RtkAudUService64", "MSI.CentralServer", "MSI_Central_Service", "DeepCool",
        "vgc", "vgtray", "EasyAntiCheat", "BEService", "Overhead"
    };

    private static readonly HashSet<string> GreenNames = new(Ci)
    {
        "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "Discord", "Spotify",
        "wallpaper32", "wallpaper64", "webwallpaper32", "Teams", "ms-teams", "EpicGamesLauncher", "EpicWebHelper",
        "Battle.net", "EADesktop", "GalaxyClient", "iCUE", "SignalRgb", "lghub", "lghub_agent", "RazerAppEngine",
        "WhatsApp", "Telegram", "Slack", "Zoom"
    };

    private static readonly string[] RedPathParts =
        { @"\NVIDIA Corporation\", @"\Windows Defender\", @"\Realtek\", @"\Windows Security\", @"\Microsoft Security Client\" };

    private static readonly string WinDir = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    /// <summary>Order matters: protection rules always win over allow rules.</summary>
    public static (SafetyClass safety, string reason) Classify(string name, string? path, int sessionId, bool critical,
        IEnumerable<string> protectedNames, IEnumerable<string> closeNames, IEnumerable<string> gameNames)
    {
        if (gameNames.Contains(name, Ci)) return (SafetyClass.Red, "Game or launcher in the active profile");
        if (protectedNames.Contains(name, Ci)) return (SafetyClass.Red, "In your protected list");
        if (critical) return (SafetyClass.Red, "Windows critical process");
        if (sessionId == 0) return (SafetyClass.Red, "Session 0 (system service)");
        if (RedNames.Contains(name)) return (SafetyClass.Red, "Known system, driver or security process");
        if (path == null) return (SafetyClass.Red, "Executable path not accessible; identity cannot be verified");
        if (path.StartsWith(WinDir, StringComparison.OrdinalIgnoreCase)) return (SafetyClass.Red, "Located in the Windows directory");
        if (RedPathParts.Any(p => path.Contains(p, StringComparison.OrdinalIgnoreCase))) return (SafetyClass.Red, "Driver or security vendor path");
        if (closeNames.Contains(name, Ci)) return (SafetyClass.Green, "In your close/allow list");
        if (GreenNames.Contains(name)) return (SafetyClass.Green, "Known optional application");
        return (SafetyClass.Yellow, "Unknown or may hold unsaved work; review before closing");
    }
}
