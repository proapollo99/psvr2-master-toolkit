using System.Text.Json.Nodes;
using FramePacer.Core;
using Xunit;

public class LaserTests
{
    [Fact]
    public void Ausblenden_und_zurueck_stellt_eigene_Werte_wieder_her()
    {
        var c = (JsonObject)JsonNode.Parse("{\"dashboard\":{\"laserLength\":1,\"cursorScale\":2}}");
        VrConfig.HideLaser(c, true);
        VrConfig.HideLaser(c, true);                       // zweimal aus: der gemerkte Wert bleibt
        Assert.True(VrConfig.LaserHidden(c));
        VrConfig.HideLaser(c, false);
        Assert.False(VrConfig.LaserHidden(c));
        Assert.Equal(1, VrConfig.Num(VrConfig.Section(c, "dashboard"), "laserLength"));
        Assert.False(VrConfig.Section(c, "dashboard").ContainsKey("laserRayWidthScale"));   // war nie gesetzt
        Assert.Equal(2, VrConfig.Num(VrConfig.Section(c, "dashboard"), "cursorScale"));
        Assert.Empty(VrConfig.Section(c, "playstation_vr2_ex"));
    }

    [Fact]
    public void Ohne_gemerkten_Wert_gilt_wieder_der_Standard()
    {
        var c = (JsonObject)JsonNode.Parse("{\"dashboard\":{\"laserLength\":0,\"laserRayWidthScale\":0}}");
        Assert.True(VrConfig.LaserHidden(c));
        VrConfig.HideLaser(c, false);
        Assert.Empty(VrConfig.Section(c, "dashboard"));
    }
}
