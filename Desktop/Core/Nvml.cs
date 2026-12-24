using System.Runtime.InteropServices;
using System.Text;

namespace FramePacer.Core;

/// <summary>NVIDIA-Treiberdaten direkt ueber nvml.dll (im Prozess, kein nvidia-smi).</summary>
public static class Nvml
{
    const string Dll = "nvml.dll";
    [DllImport(Dll)] static extern int nvmlInit_v2();
    [DllImport(Dll)] static extern int nvmlDeviceGetHandleByIndex_v2(uint i, out IntPtr dev);
    [DllImport(Dll, CharSet = CharSet.Ansi)] static extern int nvmlDeviceGetName(IntPtr dev, StringBuilder name, uint len);
    [DllImport(Dll, CharSet = CharSet.Ansi)] static extern int nvmlSystemGetDriverVersion(StringBuilder v, uint len);
    [StructLayout(LayoutKind.Sequential)] struct Util { public uint gpu, memory; }
    [StructLayout(LayoutKind.Sequential)] struct Mem { public ulong total, free, used; }
    [DllImport(Dll)] static extern int nvmlDeviceGetUtilizationRates(IntPtr dev, out Util u);
    [DllImport(Dll)] static extern int nvmlDeviceGetTemperature(IntPtr dev, int sensor, out uint t);
    [DllImport(Dll)] static extern int nvmlDeviceGetPowerUsage(IntPtr dev, out uint mw);
    [DllImport(Dll)] static extern int nvmlDeviceGetEnforcedPowerLimit(IntPtr dev, out uint mw);
    [DllImport(Dll)] static extern int nvmlDeviceGetClockInfo(IntPtr dev, int type, out uint mhz);
    [DllImport(Dll)] static extern int nvmlDeviceGetMaxClockInfo(IntPtr dev, int type, out uint mhz);
    [DllImport(Dll)] static extern int nvmlDeviceGetMemoryInfo(IntPtr dev, out Mem m);
    [DllImport(Dll)] static extern int nvmlDeviceGetCurrentClocksThrottleReasons(IntPtr dev, out ulong r);
    [DllImport(Dll)] static extern int nvmlDeviceGetCurrPcieLinkGeneration(IntPtr dev, out uint g);
    [DllImport(Dll)] static extern int nvmlDeviceGetCurrPcieLinkWidth(IntPtr dev, out uint w);
    [DllImport(Dll)] static extern int nvmlDeviceGetMaxPcieLinkGeneration(IntPtr dev, out uint g);
    [DllImport(Dll)] static extern int nvmlDeviceGetMaxPcieLinkWidth(IntPtr dev, out uint w);

    // Bremsgruende (nvml.h)
    const ulong SwPowerCap = 0x4, HwSlowdown = 0x8, SwThermal = 0x20, HwThermal = 0x40, HwPowerBrake = 0x80;

    static IntPtr _dev;
    static readonly Lazy<bool> _ok = new(Init);   // parallele Aufrufer warten, bis die Initialisierung fertig ist
    public static string Name { get; private set; } = "";
    public static string Driver { get; private set; } = "";

    public static bool Available => _ok.Value;

    static bool Init()
    {
        try
        {
            if (nvmlInit_v2() != 0 || nvmlDeviceGetHandleByIndex_v2(0, out _dev) != 0) return false;
            var sb = new StringBuilder(96); nvmlDeviceGetName(_dev, sb, 96); Name = sb.ToString();
            sb.Clear(); nvmlSystemGetDriverVersion(sb, 96); Driver = sb.ToString();
            return true;
        }
        catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException) { return false; }
    }

    public sealed class Sample
    {
        public uint Util, Temp, ClockMhz, ClockMax, PcieGen, PcieGenMax, PcieWidth, PcieWidthMax;
        public double PowerW, PowerLimitW, VramUsedMb, VramTotalMb;
        public bool PowerCap, Throttle;
    }

    public static Sample Read()
    {
        if (!Available) return null;
        var s = new Sample();
        if (nvmlDeviceGetUtilizationRates(_dev, out var u) == 0) s.Util = u.gpu;
        nvmlDeviceGetTemperature(_dev, 0, out s.Temp);
        if (nvmlDeviceGetPowerUsage(_dev, out var p) == 0) s.PowerW = p / 1000.0;
        if (nvmlDeviceGetEnforcedPowerLimit(_dev, out var pl) == 0) s.PowerLimitW = pl / 1000.0;
        nvmlDeviceGetClockInfo(_dev, 0, out s.ClockMhz); nvmlDeviceGetMaxClockInfo(_dev, 0, out s.ClockMax);
        if (nvmlDeviceGetMemoryInfo(_dev, out var m) == 0) { s.VramUsedMb = m.used / 1048576.0; s.VramTotalMb = m.total / 1048576.0; }
        if (nvmlDeviceGetCurrentClocksThrottleReasons(_dev, out var r) == 0)
        { s.PowerCap = (r & SwPowerCap) != 0; s.Throttle = (r & (HwSlowdown | SwThermal | HwThermal | HwPowerBrake)) != 0; }
        nvmlDeviceGetCurrPcieLinkGeneration(_dev, out s.PcieGen); nvmlDeviceGetCurrPcieLinkWidth(_dev, out s.PcieWidth);
        nvmlDeviceGetMaxPcieLinkGeneration(_dev, out s.PcieGenMax); nvmlDeviceGetMaxPcieLinkWidth(_dev, out s.PcieWidthMax);
        return s;
    }
}

/// <summary>Windows-Leistungsdaten (PDH) im Prozess: GPU-Last je Prozess und CPU je Kern.</summary>
public sealed class PdhCounters : IDisposable
{
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhOpenQueryW(string src, IntPtr user, out IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhAddEnglishCounterW(IntPtr q, string path, IntPtr user, out IntPtr c);
    [DllImport("pdh.dll")] static extern int PdhCollectQueryData(IntPtr q);
    [DllImport("pdh.dll", CharSet = CharSet.Unicode)] static extern int PdhGetFormattedCounterArrayW(IntPtr c, uint fmt, ref uint size, out uint count, IntPtr buf);
    [DllImport("pdh.dll")] static extern int PdhCloseQuery(IntPtr q);
    const uint PDH_FMT_DOUBLE = 0x200, PDH_MORE_DATA = 0x800007D2;

    readonly IntPtr _q, _gpu, _cpu;

    public PdhCounters()
    {
        PdhOpenQueryW(null, IntPtr.Zero, out _q);
        PdhAddEnglishCounterW(_q, @"\GPU Engine(*)\Utilization Percentage", IntPtr.Zero, out _gpu);
        PdhAddEnglishCounterW(_q, @"\Processor(*)\% Processor Time", IntPtr.Zero, out _cpu);
        PdhCollectQueryData(_q);
    }

    public void Collect() => PdhCollectQueryData(_q);

    List<(string name, double val)> Array(IntPtr c)
    {
        var list = new List<(string, double)>();
        uint size = 0;
        int r = PdhGetFormattedCounterArrayW(c, PDH_FMT_DOUBLE, ref size, out uint n, IntPtr.Zero);
        if ((uint)r != PDH_MORE_DATA || size == 0) return list;
        var buf = Marshal.AllocHGlobal((int)size);
        try
        {
            if (PdhGetFormattedCounterArrayW(c, PDH_FMT_DOUBLE, ref size, out n, buf) != 0) return list;
            int item = IntPtr.Size + 16;   // PDH_FMT_COUNTERVALUE_ITEM_W: Name-Zeiger + {CStatus, Fuellung, double}
            for (int i = 0; i < n; i++)
            {
                var p = buf + i * item;
                var name = Marshal.PtrToStringUni(Marshal.ReadIntPtr(p));
                uint status = (uint)Marshal.ReadInt32(p + IntPtr.Size);
                double v = BitConverter.Int64BitsToDouble(Marshal.ReadInt64(p + IntPtr.Size + 8));
                if (status == 0 || status == 1) list.Add((name, v));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    /// <summary>3D-Auslastung je Prozess-ID in Prozent.</summary>
    public Dictionary<int, double> GpuByProcess()
    {
        var d = new Dictionary<int, double>();
        foreach (var (name, v) in Array(_gpu))
        {
            if (v <= 0 || !name.Contains("engtype_3D")) continue;
            var m = System.Text.RegularExpressions.Regex.Match(name, @"pid_(\d+)_");
            if (!m.Success) continue;
            int pid = int.Parse(m.Groups[1].Value);
            d[pid] = d.GetValueOrDefault(pid) + v;
        }
        return d;
    }

    /// <summary>(Schnitt aller Kerne, staerkster Kern) in Prozent.</summary>
    public (double avg, double max) Cpu()
    {
        var cores = Array(_cpu).Where(x => x.name != "_Total").Select(x => x.val).ToList();
        return cores.Count == 0 ? (0, 0) : (cores.Average(), cores.Max());
    }

    public void Dispose() => PdhCloseQuery(_q);
}
