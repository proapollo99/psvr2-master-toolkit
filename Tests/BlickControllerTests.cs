using Xunit;

public class BlickControllerTests
{
    [Fact]
    public void Virtueller_Controller_zaehlt_nicht_als_echter()
    {
        Assert.False(FramePacer.OpenVR.IsRealModel("PSVR2 Toolkit Blick-Controller"));
        Assert.True(FramePacer.OpenVR.IsRealModel("PlayStation VR2 Sense Controller (R)"));
        Assert.True(FramePacer.OpenVR.IsRealModel(""));
        Assert.False(FramePacer.OpenVR.IsRealModel("PSVR2 Hand Left"));
    }

    [Fact]
    public void Im_Spiel_nur_mit_Freigabe()
    {
        var cfg = System.Text.Json.Nodes.JsonNode.Parse("{\"steam.app.1\":{\"psvr2toolsBlick\":true},\"steam.app.2\":{}}").AsObject();
        Assert.True(FramePacer.App.Controls.HeadDot.Released(0, false, null, cfg));
        Assert.True(FramePacer.App.Controls.HeadDot.Released(5, true, null, cfg));
        Assert.True(FramePacer.App.Controls.HeadDot.Released(5, false, "steam.app.1", cfg));
        Assert.False(FramePacer.App.Controls.HeadDot.Released(5, false, "steam.app.2", cfg));
        Assert.False(FramePacer.App.Controls.HeadDot.Released(5, false, "steam.app.3", cfg));
        Assert.False(FramePacer.App.Controls.HeadDot.Released(5, false, null, cfg));
    }
}
