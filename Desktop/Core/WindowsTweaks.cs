using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace FramePacer.Core;

/// <summary>Windows-Bremsen: Game DVR, Spielmodus, USB-Energiesparen (ueber die Energie-API, kein powercfg).</summary>
public static class WindowsTweaks
{
    // Feldnamen nicht aendern: vorhandene windows.json-Sicherungen bleiben lesbar
    public sealed class State
    {
        public int? GameDVR_Enabled { get; set; }
        public int? AppCaptureEnabled { get; set; }
        public int? AutoGameModeEnabled { get; set; }
        public int? UsbSuspendAc { get; set; }
        public string PowerScheme { get; set; }
        public int? PcieLinkAc { get; set; }
        public int? SleepAc { get; set; }
    }

    const string KDvr = @"HKEY_CURRENT_USER\System\GameConfigStore";
    const string KCap = @"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\GameDVR";
    const string KBar = @"HKEY_CURRENT_USER\Software\Microsoft\GameBar";
    static Guid UsbGroup = new("2a737441-1930-4402-8d77-b2bebba308a3");
    static Guid UsbSetting = new("48e6b7a6-50f5-4782-a5d4-53bb8f07e226");
    static Guid PcieGroup = new("501a4d13-42af-4429-9fd1-a8218c268e20");      // PCI Express
    static Guid PcieSetting = new("ee12f906-d277-404b-b6da-e5fa1a576df5");    // Link State Power Management (0 = aus)
    static Guid SleepGroup = new("238c9fa8-0aad-41ed-83f4-97be242c8f20");
    static Guid SleepSetting = new("29f6c1db-86da-48c5-9fdb-f2b67b1f44da");   // Energiesparmodus nach (0 = nie)
    static readonly Guid HighPerf = new("8c5e7fda-e8bf-4a96-9a85-a6e23a8c635c");
    static readonly Guid Ultimate = new("e9a42b02-d5df-448d-aa00-03f14749eb61");
    static readonly Guid OwnPlan = new("b7f0c2a4-5d1e-4c8a-9f3b-70a2e6d4c915");   // Kopie von Höchstleistung, falls die Vorlage nicht aktivierbar ist

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("powrprof.dll")] static extern uint PowerReadACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, out uint value);
    [DllImport("powrprof.dll")] static extern uint PowerWriteACValueIndex(IntPtr root, ref Guid scheme, ref Guid sub, ref Guid setting, uint value);
    [DllImport("powrprof.dll")] static extern uint PowerDuplicateScheme(IntPtr root, ref Guid src, ref IntPtr dest);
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

    static int? ReadAc(Guid sub, Guid setting) => ActiveScheme(out var g) && PowerReadACValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, out var v) == 0 ? (int)v : null;

    static void WriteAc(Guid sub, Guid setting, int? value)
    {
        if (value == null || !ActiveScheme(out var g)) return;
        PowerWriteACValueIndex(IntPtr.Zero, ref g, ref sub, ref setting, (uint)value.Value);
        PowerSetActiveScheme(IntPtr.Zero, ref g);
    }

    public static int? UsbSuspendAc { get => ReadAc(UsbGroup, UsbSetting); set => WriteAc(UsbGroup, UsbSetting, value); }
    public static int? PcieLinkAc { get => ReadAc(PcieGroup, PcieSetting); set => WriteAc(PcieGroup, PcieSetting, value); }
    public static int? SleepAc { get => ReadAc(SleepGroup, SleepSetting); set => WriteAc(SleepGroup, SleepSetting, value); }

    public static string ActiveSchemeGuid => ActiveScheme(out var g) ? g.ToString() : null;
    public static bool HighPerfPlan => ActiveScheme(out var g) && (g == HighPerf || g == Ultimate || g == OwnPlan);

    /// <summary>Energieplan „Höchstleistung“ aktivieren; fehlt er (z. B. Laptops), wird er aus der Vorlage neu angelegt.</summary>
    public static void SetHighPerfPlan()
    {
        var g = HighPerf;
        if (PowerSetActiveScheme(IntPtr.Zero, ref g) == 0) return;
        var own = OwnPlan;
        if (PowerSetActiveScheme(IntPtr.Zero, ref own) == 0) return;   // früher angelegte Kopie wiederverwenden
        // Ziel-GUID vorgeben, damit nie mehr als eine Kopie entsteht
        var p = Marshal.AllocHGlobal(Marshal.SizeOf<Guid>());
        try
        {
            Marshal.StructureToPtr(OwnPlan, p, false);
            var dest = p;
            if (PowerDuplicateScheme(IntPtr.Zero, ref g, ref dest) != 0 || PowerSetActiveScheme(IntPtr.Zero, ref own) != 0)
                throw new InvalidOperationException("Energieplan „Höchstleistung“ lässt sich nicht anlegen oder aktivieren.");
        }
        finally { Marshal.FreeHGlobal(p); }
    }

    public static State Snapshot() => new()
    {
        GameDVR_Enabled = Reg(KDvr, "GameDVR_Enabled"),
        AppCaptureEnabled = Reg(KCap, "AppCaptureEnabled"),
        AutoGameModeEnabled = Reg(KBar, "AutoGameModeEnabled"),
        UsbSuspendAc = UsbSuspendAc,
        PowerScheme = ActiveSchemeGuid,
        PcieLinkAc = PcieLinkAc,
        SleepAc = SleepAc,
    };

    public static bool GameDvrOff => Reg(KDvr, "GameDVR_Enabled") == 0;
    public static bool GameModeOn => Reg(KBar, "AutoGameModeEnabled") != 0;   // Standard (nicht gesetzt) = an
    public static bool UsbSuspendOff => UsbSuspendAc == 0;
    public static bool PcieLinkOff => PcieLinkAc == 0;
    public static bool SleepNever => SleepAc == 0;
    public static bool AllOptimal => GameDvrOff && GameModeOn && UsbSuspendOff && HighPerfPlan && PcieLinkOff && SleepNever;

    /// <summary>Alle Windows-Einstellungen mit Ist-Zustand für die Rot/Grün-Anzeige.</summary>
    public static (string Name, bool Ok, string Text)[] Checks() => new[]
    {
        ("Energieplan", HighPerfPlan, HighPerfPlan ? "Energieplan: Höchstleistung" : $"Energieplan „{ActiveSchemeName()}“ – Höchstleistung nötig"),
        ("Game DVR", GameDvrOff, GameDvrOff ? "Game DVR: aus" : "Game DVR: an – kostet Leistung"),
        ("Spielmodus", GameModeOn, GameModeOn ? "Spielmodus: an" : "Spielmodus: aus"),
        ("USB-Energiesparen", UsbSuspendOff, UsbSuspendOff ? "USB-Energiesparen: aus" : "USB-Energiesparen: an – kann Aussetzer verursachen"),
        ("PCIe-Energiesparen", PcieLinkOff, PcieLinkOff ? "PCIe-Energiesparen (Link State): aus" : "PCIe-Energiesparen: an – kann die Grafikkarte bremsen"),
        ("Ruhezustand", SleepNever, SleepNever ? "Energiesparmodus (Netzbetrieb): nie" : "Energiesparmodus (Netzbetrieb): geht nach Zeit schlafen"),
    };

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
        SetGameDvr(true); SetGameMode(true);
        try { SetHighPerfPlan(); }   // zuerst: die folgenden Werte gelten für den dann aktiven Plan
        catch (InvalidOperationException ex) { AppLog.Warn(ex.Message); }
        SetUsbSuspend(true); PcieLinkAc = 0; SleepAc = 0;
        var rest = Checks().Where(c => !c.Ok).Select(c => c.Name).ToList();
        if (rest.Count == 0) AppLog.Ok("Windows optimal: Höchstleistung, Game DVR aus, Spielmodus an, USB-/PCIe-Energiesparen aus, kein Schlafmodus am Netz.");
        else AppLog.Warn("Nicht übernommen (ggf. durch Richtlinie oder Hersteller-Energieplan gesperrt): " + string.Join(", ", rest));
    }

    /// <summary>false = der gesicherte Energieplan fehlt, seine Werte wurden nicht zurueckgesetzt.</summary>
    public static bool Restore(State s)
    {
        if (s == null) return true;
        if (s.GameDVR_Enabled is int a) Registry.SetValue(KDvr, "GameDVR_Enabled", a, RegistryValueKind.DWord);
        if (s.AppCaptureEnabled is int b) Registry.SetValue(KCap, "AppCaptureEnabled", b, RegistryValueKind.DWord);
        if (s.AutoGameModeEnabled is int c) Registry.SetValue(KBar, "AutoGameModeEnabled", c, RegistryValueKind.DWord);
        if (s.PowerScheme != null && !(Guid.TryParse(s.PowerScheme, out var ps) && PowerSetActiveScheme(IntPtr.Zero, ref ps) == 0))
        {
            AppLog.Warn("Gesicherter Energieplan fehlt – USB-, PCIe- und Schlaf-Werte bleiben unverändert.");
            return false;   // sonst landeten sie im gerade aktiven, fremden Plan
        }
        if (s.UsbSuspendAc is int d) UsbSuspendAc = d;
        if (s.PcieLinkAc is int e) PcieLinkAc = e;
        if (s.SleepAc is int f) SleepAc = f;
        return true;
    }

    public static bool HagsOn => Reg(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\GraphicsDrivers", "HwSchMode") == 2;
    public static bool MemoryIntegrityOn => Reg(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity", "Enabled") == 1;
}
