namespace FramePacer.Core;

/// <summary>Auswertung des Tausch-Tests: erst normal halten, dann mit vertauschten Haenden. Wandern die Spruenge
/// mit dem Geraet, ist es der Controller; bleiben sie an derselben Hand, liegt es an der Umgebung auf dieser Seite.</summary>
public static class SwapTest
{
    /// <summary>Spontane Spruenge eines Geraets ("Links"/"Rechts"): ohne die Korrektur direkt nach einem Trackingverlust.</summary>
    public static int Jumps(IReadOnlyList<CtlEvent> events, string device) => events.Count(e =>
        !e.FromDriver && e.Device == device && e.Kind.StartsWith("Positionssprung")
        && !events.Any(l => l.Device == device && (l.Kind.StartsWith("Tracking verloren") || l.Kind.StartsWith("Tracking wieder"))
            && (e.Time - l.Time).TotalSeconds is >= -0.5 and <= 1.5));

    /// <param name="l1">Spruenge linker Controller, Durchgang 1 (linke Hand)</param>
    /// <param name="r1">rechter Controller, Durchgang 1 (rechte Hand)</param>
    /// <param name="l2">linker Controller, Durchgang 2 (rechte Hand)</param>
    /// <param name="r2">rechter Controller, Durchgang 2 (linke Hand)</param>
    public static (Level level, string text) Verdict(int l1, int r1, int l2, int r2)
    {
        int all = l1 + r1 + l2 + r2;
        if (all == 0) return (Level.Ok, "Keine Sprünge in beiden Durchgängen.");
        if (all < 3) return (Level.Info, $"Nur {all} Sprung/Sprünge – zu wenig für eine Aussage. Test wiederholen.");
        // Mindestens 80 % der Spruenge und in beiden Durchgaengen: erst dann zaehlt es als Muster
        bool Clear(int a, int b) => a > 0 && b > 0 && (a + b) * 5 >= all * 4;
        if (Clear(l1, l2)) return (Level.Warn, "Die Sprünge wandern mit dem linken Controller – er selbst ist verdächtig (Leuchtring, Sensor, Akku).");
        if (Clear(r1, r2)) return (Level.Warn, "Die Sprünge wandern mit dem rechten Controller – er selbst ist verdächtig (Leuchtring, Sensor, Akku).");
        if (Clear(l1, r2)) return (Level.Warn, "Die Sprünge bleiben an der linken Hand – eher die Umgebung links (Spiegel, Fenster, Lampe).");
        if (Clear(r1, l2)) return (Level.Warn, "Die Sprünge bleiben an der rechten Hand – eher die Umgebung rechts (Spiegel, Fenster, Lampe).");
        return (Level.Info, "Kein klares Muster – weder ein Controller noch eine Seite fällt eindeutig auf. Test wiederholen.");
    }
}
