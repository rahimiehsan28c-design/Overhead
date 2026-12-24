using System.Runtime.InteropServices;
using System.Windows.Input;
using System.Windows.Interop;

namespace Overhead;

/// <summary>System-wide hotkey via RegisterHotKey (no keyboard hook, no polling). Works while the window is hidden.</summary>
public sealed class GlobalHotkey : IDisposable
{
    [DllImport("user32.dll")] private static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] private static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    private const int WmHotkey = 0x0312;
    private readonly int Id;
    private readonly HwndSource _src;
    private readonly Action _onPressed;
    private bool _registered;

    public GlobalHotkey(IntPtr hwnd, Action onPressed, int id = 0x4F48)
    {
        _onPressed = onPressed; Id = id;
        _src = HwndSource.FromHwnd(hwnd);
        _src.AddHook(Hook);
    }

    /// <summary>Parses e.g. "Ctrl+Shift+O". Returns null on success, otherwise an error message.</summary>
    public string? Register(string gesture)
    {
        Unregister();
        if (!TryParse(gesture, out var mods, out var vk)) return $"Invalid hotkey '{gesture}'. Use e.g. Ctrl+Shift+O or Alt+F10.";
        _registered = RegisterHotKey(_src.Handle, Id, mods | 0x4000 /* MOD_NOREPEAT */, vk);
        return _registered ? null : $"Hotkey '{gesture}' is already used by another application.";
    }

    public static bool TryParse(string gesture, out uint mods, out uint vk)
    {
        mods = 0; vk = 0;
        var parts = gesture.Split('+', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return false;
        foreach (var p in parts[..^1])
            switch (p.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= 0x2; break;
                case "alt": mods |= 0x1; break;
                case "shift": mods |= 0x4; break;
                case "win": mods |= 0x8; break;
                default: return false;
            }
        if (!Enum.TryParse<Key>(parts[^1], true, out var key) || key == Key.None) return false;
        vk = (uint)KeyInterop.VirtualKeyFromKey(key);
        return vk != 0;
    }

    private IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == WmHotkey && wParam.ToInt32() == Id) { _onPressed(); handled = true; }
        return IntPtr.Zero;
    }

    private void Unregister() { if (_registered) { UnregisterHotKey(_src.Handle, Id); _registered = false; } }
    public void Dispose() { Unregister(); _src.RemoveHook(Hook); }
}
