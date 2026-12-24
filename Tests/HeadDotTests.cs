using FramePacer.App.Controls;
using FramePacer.Core;
using Xunit;

public class HeadDotTests
{
    static DeviceSnapshot Snap(DevState hmd, DevState l, DevState r) =>
        new(new("Brille", hmd, "", 0, false), new("Links", l, "", 0, false), new("Rechts", r, "", 0, false));

    [Fact]
    public void Punkt_nur_ohne_Controller_und_mit_eingeschalteter_Funktion()
    {
        var aus = Snap(DevState.Active, DevState.Off, DevState.Off);
        Assert.True(HeadDot.Wanted(aus, true, false));
        Assert.True(HeadDot.Wanted(aus, false, true));
        Assert.False(HeadDot.Wanted(aus, false, false));
        Assert.False(HeadDot.Wanted(Snap(DevState.Active, DevState.Active, DevState.Off), true, true));
        Assert.False(HeadDot.Wanted(Snap(DevState.Active, DevState.Off, DevState.NoTracking), true, true));
        Assert.False(HeadDot.Wanted(Snap(DevState.Off, DevState.Off, DevState.Off), true, true));
    }

    [Fact]
    public void Punkt_folgt_der_Menueflaeche()
    {
        Assert.Equal(0.95f, HeadDot.Depth(1.3f, 0), 3);        // Menü offen, keine Fläche gemessen
        Assert.Equal(0.95f, HeadDot.Depth(1.3f, 0.98f), 3);    // näher: sofort
        Assert.Equal(0.99f, HeadDot.Depth(0.95f, 1.18f), 3);   // weiter weg: gleitend
        Assert.Equal(1.10f, HeadDot.Depth(1.10f, 0), 3);       // Blick neben die Fläche: bleibt
        Assert.Equal(0.60f, HeadDot.Depth(1.10f, 0.2f), 3);    // nie direkt vor den Augen
    }

    [Fact]
    public void Ladekreis_fuellt_sich_ab_oben_und_veraltet()
    {
        Assert.Equal(0, HeadDot.Steps(10_000L * 1024 + 500, 11_000));
        Assert.Equal(12, HeadDot.Steps(10_000L * 1024 + 500, 10_100));
        Assert.Equal(HeadDot.RingSteps, HeadDot.Steps(10_000L * 1024 + 1000, 10_100));
        var half = HeadDot.RingImage(0.5);
        Assert.Equal(255, half[(32 * 64 + 58) * 4 + 3]);   // rechts gefüllt
        Assert.Equal(0, half[(32 * 64 + 5) * 4 + 3]);      // links noch leer
        Assert.Equal(0, half[(32 * 64 + 32) * 4 + 3]);     // Mitte frei für den Punkt
    }

    [Fact]
    public void Punktbild_ist_in_der_Mitte_weiss_und_an_den_Ecken_durchsichtig()
    {
        var img = HeadDot.Image();
        Assert.Equal(64 * 64 * 4, img.Length);
        Assert.Equal(0, img[3]);
        Assert.Equal(255, img[(32 * 64 + 32) * 4]);
    }
}
