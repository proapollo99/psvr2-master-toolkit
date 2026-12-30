using System.IO;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

public sealed class HandTrackingTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "psvr2hand-test-" + Guid.NewGuid().ToString("N"));
    public HandTrackingTests() => Directory.CreateDirectory(_dir);
    public void Dispose() { try { Directory.Delete(_dir, true); } catch { } }

    [Theory]
    [InlineData("{\"finger\":\"voll\"}", "voll")]
    [InlineData("{\"finger\":\"sicher\"}", "sicher")]
    [InlineData("{\"finger\":\"x\"}", null)]
    [InlineData("{\"finger\":5}", null)]
    [InlineData("[]", null)]
    [InlineData("kaputt", null)]
    public void Finger_LiestNurGueltigeWerte(string json, string expected)
    {
        File.WriteAllText(Path.Combine(_dir, "einstellungen.json"), json);
        Assert.Equal(expected, HandTracking.Finger(_dir));
    }

    [Fact]
    public void LeererOrdner_IstNichtInstalliert()
    {
        Assert.False(HandTracking.IsInstalled(_dir));
        Assert.False(HandTracking.IsInstalled(null));
        Assert.Null(HandTracking.Finger(_dir));
    }

    [Fact]
    public void Problem_ErkenntFehlendeDateienUmgebungUndTreiber()
    {
        var vr = Path.Combine(_dir, "openvrpaths.vrpath");
        void Make(string f, string text = "")
        {
            Directory.CreateDirectory(Path.GetDirectoryName(Path.Combine(_dir, f)));
            File.WriteAllText(Path.Combine(_dir, f), text);
        }
        Assert.False(HandTracking.Problem(_dir, vr).Value.Repairable);
        foreach (var f in new[] { "handtracking.ps1", "modus.py", "dienst.py", @"python\python.exe", @"site-packages\x", @"modelle\palm_detection_mediapipe_2023feb.onnx",
            @"modelle\handpose_estimation_psvr2.onnx", @"treiber\psvr2hands\bin\win64\driver_psvr2hands.dll" }) Make(f);
        Assert.Contains("Python", HandTracking.Problem(_dir, vr).Value.Text);
        Make(@".venv\Scripts\python.exe"); Make(@".venv\Lib\site-packages\handtracking.pth"); Make(@".venv\pyvenv.cfg", "home = " + Path.Combine(_dir, "python"));
        Assert.Contains("Treiber", HandTracking.Problem(_dir, vr).Value.Text);
        File.WriteAllText(vr, System.Text.Json.JsonSerializer.Serialize(new { external_drivers = new[] { Path.Combine(_dir, "treiber", "psvr2hands") } }));
        Assert.Null(HandTracking.Problem(_dir, vr));
    }

    [Fact]
    public async Task SetFinger_LehntUnbekanntenModusAb() =>
        await Assert.ThrowsAsync<ArgumentException>(() => HandTracking.SetFinger(_dir, "x; calc"));
}
