using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

public class SwapTestTests
{
    [Theory]
    [InlineData(4, 0, 3, 0, "mit dem linken Controller")]
    [InlineData(0, 4, 0, 3, "mit dem rechten Controller")]
    [InlineData(4, 0, 0, 3, "an der linken Hand")]
    [InlineData(0, 4, 3, 0, "an der rechten Hand")]
    [InlineData(0, 0, 0, 0, "Keine Sprünge")]
    [InlineData(1, 0, 1, 0, "zu wenig")]
    [InlineData(5, 0, 0, 0, "Kein klares Muster")]
    [InlineData(2, 2, 2, 2, "Kein klares Muster")]
    public void Verdict(int l1, int r1, int l2, int r2, string expected) => Assert.Contains(expected, SwapTest.Verdict(l1, r1, l2, r2).text);

    [Fact]
    public void JumpAfterReacquireIsNotCounted()
    {
        var t = new DateTime(2026, 12, 20, 2, 0, 0);
        var ev = new List<CtlEvent>
        {
            new(t, "Links", "Positionssprung", "", Level.Warn, false),
            new(t.AddSeconds(5), "Links", "Tracking wieder da (Treiber)", "", Level.Info, true),
            new(t.AddSeconds(5.001), "Links", "Positionssprung", "", Level.Warn, false),
            new(t.AddSeconds(9), "Links", "Positionssprung (Treiber)", "", Level.Warn, true),
        };
        Assert.Equal(1, SwapTest.Jumps(ev, "Links"));
        Assert.Equal(0, SwapTest.Jumps(ev, "Rechts"));
    }
}
