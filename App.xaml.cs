using Overhead.Services;
using Overhead.ViewModels;
using System.Windows;
using System.Windows.Interop;

namespace Overhead;

public partial class App : Application
{
    private static System.Windows.Forms.NotifyIcon? _tray;
    private static MainViewModel? _vm;
    private static bool _exiting;
    private NvmlService? _nvml;
    private HardwareMonitorService? _hw;

    private void Application_Startup(object sender, StartupEventArgs e)
    {
        var settings = AppSettings.Load();
        MainViewModel.ApplyAccent(settings.Accent);
        _nvml = new NvmlService();
        _hw = new HardwareMonitorService(settings.EnableCpuSensors, settings.EnableGpuSensors);
        _vm = new MainViewModel(settings, _hw, _nvml, new GpuCounters());

        var w = new MainWindow { DataContext = _vm };
        MainWindow = w;
        RestoreBounds(w, settings);
        w.SourceInitialized += (_, _) =>
        {
            var h = new WindowInteropHelper(w).Handle;
            _hotkey = new GlobalHotkey(h, ToggleWindow);
            _overlayHotkey = new GlobalHotkey(h, ToggleOverlay, 0x4F49);
            ApplyHotkey();
        };
        w.Closing += (_, a) => { if (!_exiting && _vm.Settings.MinimizeToTray) { a.Cancel = true; HideToTray(); } else ExitApp(); };
        w.StateChanged += (_, _) =>
        {
            if (w.WindowState == WindowState.Minimized && _vm.Settings.MinimizeToTray) HideToTray();
            else _vm.UiVisible = w.WindowState != WindowState.Minimized;
        };

        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Show Overhead", null, (_, _) => ShowFromTray());
        menu.Items.Add("Toggle compact overlay", null, (_, _) => ToggleOverlay());
        menu.Items.Add("Pause / resume monitoring", null, (_, _) => _vm.ToggleMonitoringCommand.Execute(null));
        menu.Items.Add("Exit", null, (_, _) => ExitApp());
        _tray = new System.Windows.Forms.NotifyIcon
        {
            Icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath!) ?? System.Drawing.SystemIcons.Application,
            Text = $"Overhead · {settings.Hotkey} window · {settings.OverlayHotkey} overlay", Visible = true, ContextMenuStrip = menu
        };
        _tray.DoubleClick += (_, _) => ShowFromTray();
        w.Show();
    }

    private static GlobalHotkey? _hotkey, _overlayHotkey;
    private static OverlayWindow? _overlay;

    /// <summary>Registers both hotkeys from settings; returns an error message or null.</summary>
    public static string? ApplyHotkey()
    {
        var a = _hotkey?.Register(_vm!.Settings.Hotkey);
        var b = _overlayHotkey?.Register(_vm!.Settings.OverlayHotkey);
        return a ?? b;
    }

    /// <summary>Compact always-on-top stats strip. Never takes focus from the game.</summary>
    public static void ToggleOverlay()
    {
        if (_vm == null) return;
        var s = _vm.Settings;
        if (_overlay == null)
        {
            _overlay = new OverlayWindow { DataContext = _vm };
            if (s.OverlayLeft is double l && s.OverlayTop is double t &&
                l >= SystemParameters.VirtualScreenLeft && t >= SystemParameters.VirtualScreenTop &&
                l < SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth - 50 &&
                t < SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight - 30)
            { _overlay.WindowStartupLocation = WindowStartupLocation.Manual; _overlay.Left = l; _overlay.Top = t; }
            else { _overlay.Left = SystemParameters.WorkArea.Right - 760; _overlay.Top = SystemParameters.WorkArea.Top + 20; }
            _overlay.LocationChanged += (_, _) => { s.OverlayLeft = _overlay.Left; s.OverlayTop = _overlay.Top; };
        }
        if (_overlay.IsVisible) { _overlay.Hide(); _vm.OverlayVisible = false; }
        else { _overlay.Show(); _vm.OverlayVisible = true; }
    }

    public static void SetOverlay(bool visible)
    {
        if ((_overlay?.IsVisible ?? false) != visible) ToggleOverlay();
    }

    /// <summary>Hotkey toggle. Shows without activating so a running game keeps keyboard focus.</summary>
    private static void ToggleWindow()
    {
        var w = Current.MainWindow;
        if (w == null) return;
        if (w.IsVisible && w.WindowState != WindowState.Minimized) HideToTray();
        else ShowFromTray(activate: false);
    }

    private static void RestoreBounds(Window w, AppSettings s)
    {
        w.Width = s.WinWidth; w.Height = s.WinHeight;
        if (s.WinLeft is double l && s.WinTop is double t &&
            l >= SystemParameters.VirtualScreenLeft && t >= SystemParameters.VirtualScreenTop &&
            l + 100 <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth &&
            t + 50 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight)
        { w.WindowStartupLocation = WindowStartupLocation.Manual; w.Left = l; w.Top = t; }
        if (s.WinMaximized) w.Loaded += (_, _) => w.WindowState = WindowState.Maximized;
    }

    private static void SaveBounds()
    {
        if (Current.MainWindow is not { } w || _vm == null) return;
        var r = w.WindowState == WindowState.Normal ? new Rect(w.Left, w.Top, w.Width, w.Height) : w.RestoreBounds;
        if (r.IsEmpty) return;
        var s = _vm.Settings;
        s.WinLeft = r.Left; s.WinTop = r.Top; s.WinWidth = r.Width; s.WinHeight = r.Height;
        s.WinMaximized = w.WindowState == WindowState.Maximized;
    }

    /// <summary>Hidden window = no WPF rendering; the VM also stops pushing UI updates.</summary>
    public static void HideToTray()
    {
        SaveBounds();
        Current.MainWindow?.Hide();
        if (_vm != null) _vm.UiVisible = false;
    }

    public static void ShowFromTray() => ShowFromTray(true);

    public static void ShowFromTray(bool activate)
    {
        var w = Current.MainWindow;
        if (w == null) return;
        w.ShowActivated = activate;
        w.Show();
        if (w.WindowState == WindowState.Minimized) w.WindowState = _vm?.Settings.WinMaximized == true ? WindowState.Maximized : WindowState.Normal;
        if (activate) w.Activate();
        if (_vm != null) _vm.UiVisible = true;
    }

    public static void ExitApp()
    {
        if (_exiting) return;
        _exiting = true;
        Current.Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (MainWindow?.IsVisible == true) SaveBounds();
        _hotkey?.Dispose();
        _overlayHotkey?.Dispose();
        _overlay?.Close();
        _vm?.Shutdown();
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _hw?.Dispose();
        _nvml?.Dispose();
        base.OnExit(e);
    }
}
