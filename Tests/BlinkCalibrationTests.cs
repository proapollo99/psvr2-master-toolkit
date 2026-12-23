using FramePacer.Core;
using Xunit;

public class BlinkCalibrationTests
{
    // Lidschläge als (Schließdauer, offene Zeit danach) in Sekunden, mit 120 Messwerten je Sekunde
    static List<(double, bool)> Signal(IEnumerable<(double Closed, double Open)> blinks)
    {
        var s = new List<(double, bool)>();
        double t = 0;
        void Run(double d, bool shut) { for (double end = t + d; t < end; t += 1.0 / 120) s.Add((t, shut)); }
        Run(1, false);
        foreach (var (c, o) in blinks) { Run(c, true); Run(o, false); }
        return s;
    }

    static List<(double, bool)> Groups(int n, double pause, int groups = 8) =>
        Signal(Enumerable.Range(0, groups * n).Select(i => (0.15, (i + 1) % n == 0 ? 2.0 : pause)));

    static List<(double, bool)>[] Intended(double pause) => new[] { Groups(2, pause), Groups(3, pause), Groups(4, pause) };

    static List<(double, bool)> Natural(double pause) => Signal(Enumerable.Range(0, 12).Select(i => (0.15, i % 2 == 0 ? pause : 4.0)));

    [Fact]
    public void Schnelle_Absicht_ergibt_passende_Pause()
    {
        var r = BlinkCalibration.Evaluate(Natural(0.6), Intended(0.2));
        Assert.True(r.Ok, r.Text);
        Assert.Equal(BlinkCalibration.MinGapMs, r.GapMs);
    }

    [Fact]
    public void Langsamere_Absicht_ergibt_laengere_Pause()
    {
        var r = BlinkCalibration.Evaluate(Natural(1.2), Intended(0.4));
        Assert.True(r.Ok, r.Text);
        Assert.Equal(450, r.GapMs);
    }

    [Fact]
    public void Nicht_trennbar_setzt_keinen_Wert() => Assert.False(BlinkCalibration.Evaluate(Natural(0.3), Intended(0.4)).Ok);

    [Fact]
    public void Zu_langsam_setzt_keinen_Wert() => Assert.False(BlinkCalibration.Evaluate(Natural(2), Intended(0.9)).Ok);

    [Fact]
    public void Ohne_Lidschlaege_kein_Wert()
    {
        var leer = Signal(Array.Empty<(double, double)>());
        Assert.False(BlinkCalibration.Evaluate(leer, new[] { leer, leer, leer }).Ok);
        Assert.False(BlinkCalibration.Evaluate(leer, Intended(0.2)).Ok);
    }

    [Fact]
    public void Zaehlt_wie_der_Treiber()
    {
        Assert.Equal(new[] { 1 }, BlinkCalibration.Count(Signal(new[] { (0.45, 1.0) }), 0.3).Sequences); // Augen zu = ein Lidschlag
        Assert.Empty(BlinkCalibration.Count(Signal(new[] { (1.0, 1.0) }), 0.3).Sequences);               // lange zu verworfen
        Assert.Equal(new[] { 1 }, BlinkCalibration.Count(Signal(new[] { (0.15, 0.008), (0.15, 1.0) }), 0.3).Sequences); // Aussetzer
        Assert.Equal(new[] { 2 }, BlinkCalibration.Count(Signal(new[] { (0.15, 0.02), (0.15, 1.0) }), 0.3).Sequences);
    }
}
