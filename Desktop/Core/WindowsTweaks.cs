using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Windows-Bremsen: Game DVR, Spielmodus, USB-Energiesparen (ueber die Energie-API, kein powercfg).</summary>
public static class WindowsTweaks
{
    // Feldnamen wie in der Konsolenversion (windows.json bleibt austauschbar)
    public sealed class State
    {
        public int? GameDVR_Enabled { get; set; }
        public int? AppCaptureEnabled { get; set; }
        public int? AutoGameModeEnabled { get; set; }
        public int? UsbSuspendAc { get; set; }
    }

    const string KDvr = @"HKEY_CURRENT_USER\System\GameConfigStore";
    const string KCap = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR";
    const string KBar = @"HKEY_CURRENT_USER\Software\Microsoft\GameBar";
    static Guid UsbGroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    static Guid UsbSetting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerSetActiveScheme(IntPtr root, ref Guid scheme);
    [DllImport("powrprof.dll", CharSet = CharSet.Unicode)] static extern uint PowerReadFriendlyName(IntPtr root, ref Guid scheme, IntPtr sub, IntPtr setting, IntPtr buf, ref uint size);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr p);

    static int? Reg(string key, string name) => Registry.GetValue(key, name, null) is int i ? i : null;

    static bool ActiveScheme(out Guid g)
    {
        g = Guid.Empty;
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return false;
        g = Marshal.PtrToStructure<Guid>(p); LocalFree(p); return true;
    }

    public static string ActiveSchemeName()
    {
        if (!ActiveScheme(out var g)) return "?";
        uint size = 0; PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, ref size);
        var buf = Marshal.AllocHGlobal((int)size);
        try { return PowerReadFriendlyName(IntPtr.Zero, ref g, IntPtr.Zero, IntPtr.Zero, buf, ref size) == 0 ? Marshal.PtrToStringUni(buf) : "?"; }
        finally { Marshal.FreeHGlobal(buf); }
    }

    public static int? UsbSuspendAc
    {
        get => ActiveScheme(out var g) && PowerReadACValueIndex(IntPtr.Zero, ref g, ref UsbGroup, ref UsbSetting, out var v) == 0 ? (int)v : null;
        set
        {
            if (value == null || !ActiveScheme(out var g)) return;
            PowerWriteACValueIndex(IntPtr.Zero, ref g, ref UsbGroup, ref UsbSetting, (uint)value.Value);
            PowerSetActiveScheme(IntPtr.Zero, ref g);
        }
    }

    public static State Snapshot() => new()
    {
        GameDVR_Enabled = Reg(KDvr, "GameDVR_Enabled"),
        AppCaptureEnabled = Reg(KCap, "AppCaptureEnabled"),
        AutoGameModeEnabled = Reg(KBar, "AutoGameModeEnabled"),
        UsbSuspendAc = UsbSuspendAc,
    };

    public static bool GameDvrOff => Reg(KDvr, "GameDVR_Enabled") == 0;
    public static bool GameModeOn => Reg(KBar, "AutoGameModeEnabled") != 0;   // Standard (nicht gesetzt) = an
    public static bool UsbSuspendOff => UsbSuspendAc == 0;
    public static bool AllOptimal => GameDvrOff && GameModeOn && UsbSuspendOff;

    public static void SetGameDvr(bool off)
    {
        Registry.SetValue(KDvr, "GameDVR_Enabled", off ? 0 : 1, RegistryValueKind.DWord);
        Registry.SetValue(KCap, "AppCaptureEnabled", off ? 0 : 1, RegistryValueKind.DWord);
    }
    public static void SetGameMode(bool on) => Registry.SetValue(KBar, "AutoGameModeEnabled", on ? 1 : 0, RegistryValueKind.DWord);
    public static void SetUsbSuspend(bool off) => UsbSuspendAc = off ? 0 : 1;

    public static void ApplyOptimal()
    {
        Backups.Create("windows");
        SetGameDvr(true); SetGameMode(true); SetUsbSuspend(true);
        AppLog.Ok("Windows-Bremsen gelöst: Game DVR aus, Spielmodus an, USB-Energiesparen aus.");
    }

    public static void Restore(State s)
    {
        if (s == null) return;
        if (s.GameDVR_Enabled is int a) Registry.SetValue(KDvr, "GameDVR_Enabled", a, RegistryValueKind.DWord);
        if (s.AppCaptureEnabled is int b) Registry.SetValue(KCap, "AppCaptureEnabled", b, RegistryValueKind.DWord);
        if (s.AutoGameModeEnabled is int c) Registry.SetValue(KBar, "AutoGameModeEnabled", c, RegistryValueKind.DWord);
        if (s.UsbSuspendAc is int d) UsbSuspendAc = d;
    }

    public static bool HagsOn => Reg(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") == 2;
    public static bool MemoryIntegrityOn => Reg(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") == 1;
}
