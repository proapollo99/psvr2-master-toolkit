using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace FramePacer.Core;

/// <summary>Technik-Werte aus dem Treiberprotokoll fuer die Uebersicht nach einem Test.
/// [LedDiag]-Zeilen und SET_SYNC_PHASE schreibt nur der Eigenbau-Treiber bzw. das Toolkit.</summary>
public static class TechStats
{
    /// <summary>Ein LED-Teilschritt, am laufenden Treiber gemessen (Sony v1.x: 105 µs).</summary>
    const double SlotMs = 0.105;

    public sealed class Side
    {
        public int Seconds, Frames, LedMin = int.MaxValue;
        public double LedSum;
        public DateTime Last;
        public readonly int[] ByCameras = new int[5];
        public double LedMean => Frames == 0 ? 0 : LedSum / Frames;
        public double CameraPct(int min) => ByCameras.Sum() == 0 ? 0 : 100.0 * ByCameras.Skip(min).Sum() / ByCameras.Sum();
    }

    public sealed record Result(Side Left, Side Right, int Phase, int Period);

    static readonly Regex Stamp = new(@"^\w{3} (\w{3} \d+ \d{4} \d\d:\d\d:\d\d\.\d{3})", RegexOptions.Compiled);
    static readonly Regex Led = new(@"\[LedDiag\] ([LR]) Bilder/s=(\d+) LEDs mittel=([\d.]+) min=(\d+) Bilder mit 0/1/2/3/4 Kameras=(\d+)/(\d+)/(\d+)/(\d+)/(\d+)", RegexOptions.Compiled);
    static readonly Regex Sync = new(@"SET_SYNC_PHASE: phase=(\d+), period=(\d+)", RegexOptions.Compiled);

    /// <summary>LedDiag nur ab <paramref name="from"/>; die LED-Phase gilt bis zur naechsten Meldung, daher aus dem ganzen Protokoll.</summary>
    public static Result Parse(IEnumerable<string> lines, DateTime from)
    {
        Side left = new(), right = new();
        int phase = 0, period = 0;
        foreach (var line in lines)
        {
            var s = Sync.Match(line);
            if (s.Success) { phase = int.Parse(s.Groups[1].Value); period = int.Parse(s.Groups[2].Value); continue; }
            var m = Led.Match(line);
            if (!m.Success) continue;
            var t = Stamp.Match(line);
            if (!t.Success || !DateTime.TryParseExact(t.Groups[1].Value, "MMM d yyyy HH:mm:ss.fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time) || time < from) continue;
            var side = m.Groups[1].Value == "L" ? left : right;
            int Num(int g) => int.Parse(m.Groups[g].Value);
            int frames = 0;
            for (int i = 0; i < 5; i++) { side.ByCameras[i] += Num(5 + i); frames += Num(5 + i); }
            // Der Treiber schreibt nichts, solange keine Kamera den Controller sieht: Luecken als blinde Sekunden zaehlen
            int blind = side.Last == default ? 0 : Math.Max(0, (int)Math.Round((time - side.Last).TotalSeconds) - 1);
            if (blind > 0) { side.Seconds += blind; side.Frames += 60 * blind; side.ByCameras[0] += 60 * blind; side.LedMin = 0; }
            side.Last = time;
            side.Seconds++;
            side.Frames += frames;
            side.LedSum += double.Parse(m.Groups[3].Value, CultureInfo.InvariantCulture) * frames;
            side.LedMin = Math.Min(side.LedMin, Num(4));
        }
        return new Result(left, right, phase, period);
    }

    public static Result Read(DateTime from)
    {
        try
        {
            using var fs = new FileStream(Path.Combine(SteamVr.SteamPath, "logs", "vrserver.txt"), FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var rd = new StreamReader(fs);
            var lines = new List<string>();
            while (rd.ReadLine() is { } l) if (l.Contains("[LedDiag]") || l.Contains("SET_SYNC_PHASE: phase=")) lines.Add(l);
            return Parse(lines, from);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Parse(Array.Empty<string>(), from); }
    }

    public static string PhaseText(int phase, int period) => phase switch
    {
        1 => "Suchen", 2 => "Suchen (grob gefunden)", 3 => "Verfolgen", 4 => "Eingeschwungen", _ => "unbekannt",
    } + (period > 0 ? $" · {(period * SlotMs).ToString("F1", CultureInfo.GetCultureInfo("de-DE"))} ms je Blitz" : "");
}
