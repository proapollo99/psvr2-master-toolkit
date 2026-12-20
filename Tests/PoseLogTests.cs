using System.Globalization;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

public class PoseLogTests
{
    static readonly DateTime T = new(2026, 12, 20, 19, 57, 25, 578, DateTimeKind.Local);
    static double Ms(DateTime t) => new DateTimeOffset(t).ToUnixTimeMilliseconds();
    static string F(double v) => v.ToString("F4", CultureInfo.InvariantCulture);

    // 60 Positionen/s, bei T springt x um 15 cm; Sensor: Betrag 4096 (1 g), optional ein Ausschlag um T
    static PoseLog.Side Run(double spikeFactor)
    {
        var pose = new List<string> { "ms;timeOffset;result;valid;px;py;pz;vx;vy;vz" };
        for (int i = -30; i <= 30; i++)
        {
            double ms = Ms(T) + i * 16.7, x = i < 0 ? 0 : 0.15;
            pose.Add($"{ms.ToString("F3", CultureInfo.InvariantCulture)};0;200;1;{F(x)};0;0;0;0;0");
        }
        var imu = new List<string> { "ms;ax;ay;az;gx;gy;gz" };
        for (int i = -300; i <= 300; i++)
        {
            double ms = Ms(T) + i * 2, a = Math.Abs(i) <= 5 ? 4096 * spikeFactor : 4096;
            imu.Add($"{ms.ToString("F3", CultureInfo.InvariantCulture)};{F(a)};0;0;0;0;0");
        }
        var ev = new[] { new CtlEvent(T, "Links", "Positionssprung", "15 cm in 3 ms", Level.Warn, false) };
        return PoseLog.Analyze("Links", T.AddSeconds(-1), T.AddSeconds(1), ev, pose, imu);
    }

    [Fact]
    public void Calm_sensor_at_a_jump_means_camera_error()
    {
        var s = Run(1.1);
        Assert.Equal(1, s.DriverSteps);
        var f = Assert.Single(s.Findings);
        Assert.Equal(PoseLog.Cause.CameraError, f.Cause);
        Assert.InRange(f.DriverCm, 14, 16);
    }

    [Fact]
    public void Strong_sensor_spike_at_a_jump_is_real_motion()
    {
        Assert.Equal(PoseLog.Cause.RealMotion, Assert.Single(Run(300).Findings).Cause);
    }
}
