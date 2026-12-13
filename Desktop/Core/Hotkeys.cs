using System.Runtime.InteropServices;
using System.Windows.Interop;

namespace FramePacer.Core;

/// <summary>Systemweite Tastenkürzel (auch mitten im Spiel): alle mit Strg + Alt. Jede Aktion meldet sich per Sprachansage,
/// weil man mit aufgesetzter Brille den Bildschirm nicht sieht.</summary>
public static class Hotkeys
{
    [DllImport("user32.dll", SetLastError = true)] static extern bool RegisterHotKey(IntPtr hWnd, int id, uint mods, uint vk);
    [DllImport("user32.dll")] static extern bool UnregisterHotKey(IntPtr hWnd, int id);
    const uint MOD_ALT = 1, MOD_CONTROL = 2, MOD_SHIFT = 4, MOD_NOREPEAT = 0x4000;
    const int WM_HOTKEY = 0x0312;

    public sealed record Key(int Id, bool Shift, uint Vk, string Keys, string What, Action Run);
    public static List<Key> All { get; } = new();
    public static List<string> Failed { get; } = new();
    static IntPtr _hwnd;

    /// <summary>Aktionen werden vom Hauptfenster eingetragen (dort sind Seiten und Programme bekannt).</summary>
    public static void Define(bool shift, uint vk, string keys, string what, Action run) => All.Add(new Key(0x7A00 + All.Count, shift, vk, keys, what, run));

    public static void Register(IntPtr hwnd)
    {
        _hwnd = hwnd; Failed.Clear();
        foreach (var k in All)
            if (!RegisterHotKey(hwnd, k.Id, MOD_CONTROL | MOD_ALT | MOD_NOREPEAT | (k.Shift ? MOD_SHIFT : 0), k.Vk)) Failed.Add(k.Keys);
        if (Failed.Count > 0) AppLog.Warn("Tastenkürzel schon von einem anderen Programm belegt: " + string.Join(", ", Failed));
        HwndSource.FromHwnd(hwnd)?.AddHook(Hook);
    }

    public static void Unregister()
    {
        if (_hwnd == IntPtr.Zero) return;
        foreach (var k in All) UnregisterHotKey(_hwnd, k.Id);
        _hwnd = IntPtr.Zero;
    }

    static IntPtr Hook(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg != WM_HOTKEY) return IntPtr.Zero;
        var k = All.FirstOrDefault(x => x.Id == wParam.ToInt32());
        if (k == null) return IntPtr.Zero;
        handled = true;
        try { k.Run(); } catch (Exception ex) { AppLog.Warn($"Tastenkürzel {k.Keys}: {ex.Message}"); }
        return IntPtr.Zero;
    }
}
