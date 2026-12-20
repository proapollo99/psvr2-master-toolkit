using FramePacer.Core;
using Xunit;

public class TechStatsTests
{
    [Fact]
    public void Sums_led_lines_after_start_and_keeps_last_phase()
    {
        var r = TechStats.Parse(new[]
        {
            "Sun Dec 20 2026 03:00:00.000 [Info] - playstation_vr2: SET_SYNC_PHASE: phase=3, period=21, offset=300, leds=[13,255,255,255] 11",
            "Sun Dec 20 2026 03:00:00.500 [Info] - playstation_vr2: [LedDiag] L Bilder/s=60 LEDs mittel=99.0 min=1 Bilder mit 0/1/2/3/4 Kameras=60/0/0/0/0",
            "Sun Dec 20 2026 03:00:02.000 [Info] - playstation_vr2: [LedDiag] L Bilder/s=60 LEDs mittel=10.0 min=4 Bilder mit 0/1/2/3/4 Kameras=6/0/54/0/0",
            "Sun Dec 20 2026 03:00:03.000 [Info] - playstation_vr2: [LedDiag] L Bilder/s=60 LEDs mittel=20.0 min=8 Bilder mit 0/1/2/3/4 Kameras=0/0/0/60/0",
        }, new DateTime(2026, 12, 20, 3, 0, 1));
        Assert.Equal(2, r.Left.Seconds);
        Assert.Equal(120, r.Left.Frames);
        Assert.Equal(15.0, r.Left.LedMean);
        Assert.Equal(4, r.Left.LedMin);
        Assert.Equal(95.0, r.Left.CameraPct(2));
        Assert.Equal(0, r.Right.Seconds);
        Assert.Equal("Verfolgen · 2,2 ms je Blitz", TechStats.PhaseText(r.Phase, r.Period));
    }

    [Fact]
    public void Counts_missing_seconds_as_blind()
    {
        string Line(string s) => $"Sun Dec 20 2026 03:00:{s} [Info] - playstation_vr2: [LedDiag] R Bilder/s=60 LEDs mittel=10.0 min=4 Bilder mit 0/1/2/3/4 Kameras=0/0/60/0/0";
        var r = TechStats.Parse(new[] { Line("01.000"), Line("02.001"), Line("05.004") }, new DateTime(2026, 12, 20, 3, 0, 0));
        Assert.Equal(5, r.Right.Seconds);
        Assert.Equal(60.0, r.Right.CameraPct(1));
        Assert.Equal(10.0 * 180 / 300, r.Right.LedMean, 6);
    }
}
