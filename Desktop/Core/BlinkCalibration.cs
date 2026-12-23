namespace FramePacer.Core;

/// <summary>Auswertung von „Blinzeln einmessen“: sucht die Pause, mit der absichtliche Folgen erkannt werden, normales Blinzeln aber nicht.</summary>
public static class BlinkCalibration
{
    public const int DefaultGapMs = 300, MinGapMs = 250, MaxGapMs = 800; // Grenzen wie im Treiber

    public sealed record Result(bool Ok, int GapMs, string Text);

    /// <summary>Zählt wie BlinkCounter im Treiber (head_click_logic.h): Folgenlängen bei der Pause `gap` und die Pausen zwischen zwei Lidschlägen.</summary>
    public static (List<int> Sequences, List<double> Gaps, int Blinks) Count(IEnumerable<(double T, bool Closed)> samples, double gap)
    {
        var sequences = new List<int>();
        var gaps = new List<double>();
        bool closed = false, merged = false;
        double since = 0, lastEnd = 0, open = double.NaN;
        int count = 0, blinks = 0;
        double previousEnd = double.NaN; // für die Pausen, unabhängig von `gap`
        foreach (var (now, shut) in samples)
        {
            if (shut != closed)
            {
                closed = shut;
                if (closed)
                {
                    merged = count > 0 && now - lastEnd < 0.012;
                    if (merged) { count--; blinks--; }
                    else { since = now; open = now - previousEnd; }
                }
                else
                {
                    double d = now - since;
                    if (d > 0.6) { count = 0; previousEnd = double.NaN; }
                    else if (d >= 0.05)
                    {
                        if (!merged && !double.IsNaN(open)) gaps.Add(open);
                        count++; blinks++; lastEnd = previousEnd = now;
                    }
                    merged = false;
                }
                continue;
            }
            if (!closed && count > 0 && now - lastEnd > gap) { sequences.Add(count); count = 0; }
        }
        if (count > 0) sequences.Add(count);
        return (sequences, gaps, blinks);
    }

    public static Result Evaluate(IReadOnlyList<(double T, bool Closed)> normal, IReadOnlyList<(double T, bool Closed)>[] intended)
    {
        static Result Fail(string why) => new(false, 0, why + " Es wurde nichts geändert.");

        var gaps = new List<double>();
        foreach (var phase in intended)
        {
            var within = Count(phase, 1).Gaps.Where(g => g < 1).ToList(); // ab 1 s ist es die Pause zwischen zwei Folgen
            if (within.Count < 3) return Fail("Zu wenige absichtliche Lidschläge erkannt. Brille richtig aufsetzen, die Augen dazwischen ganz öffnen und noch einmal messen.");
            gaps.AddRange(within);
        }
        if (gaps.Count < 10) return Fail("Zu wenige absichtliche Lidschläge erkannt. Bitte noch einmal messen.");
        gaps.Sort();
        double longest = gaps[(int)Math.Ceiling(gaps.Count * 0.95) - 1] * 1000; // ein Ausreißer zählt nicht
        if (longest + 30 > MaxGapMs) return Fail($"Die Pausen beim absichtlichen Blinzeln waren mit {longest:F0} ms zu lang. Bitte zügiger blinzeln und noch einmal messen.");
        int gap = Math.Max(MinGapMs, (int)Math.Ceiling((longest + 30) / 50) * 50);

        for (int i = 0; i < intended.Length; i++)
        {
            var sequences = Count(intended[i], gap / 1000.0).Sequences;
            int hits = sequences.Count(n => n == i + 2), all = sequences.Count(n => n >= 2);
            if (hits < 3 || hits < all * 0.6) return Fail($"{i + 2}× blinzeln wurde nicht zuverlässig erkannt ({hits} von {all} Folgen). Bitte noch einmal messen.");
        }

        var natural = Count(normal, gap / 1000.0);
        if (natural.Blinks < 3) return Fail("Beim normalen Blinzeln kamen zu wenige Messwerte an. Brille richtig aufsetzen und noch einmal messen.");
        int wrong = natural.Sequences.Count(n => n is >= 2 and <= 4);
        if (wrong > 1) return Fail($"Absichtliches und normales Blinzeln lassen sich nicht sicher trennen: Mit {gap} ms hätte normales Blinzeln {wrong}-mal etwas ausgelöst. Bitte noch einmal messen und absichtlich schneller blinzeln.");

        var shortest = natural.Gaps.Count > 0 ? $"{natural.Gaps.Min() * 1000:F0} ms" : "keine gemessen";
        return new(true, gap, $"Vorschlag: {gap} ms. Deine Pausen bei Absicht lagen bis {longest:F0} ms, die kürzeste Pause beim normalen Blinzeln: {shortest}. " +
                              (wrong == 0 ? "Normales Blinzeln hätte nichts ausgelöst." : "Normales Blinzeln hätte einmal etwas ausgelöst."));
    }
}
