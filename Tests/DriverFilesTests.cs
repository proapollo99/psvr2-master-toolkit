using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

public class DriverFilesTests
{
    static byte[] Zip(string name)
    {
        var s = new MemoryStream();
        using (var z = new ZipArchive(s, ZipArchiveMode.Create, true))
        using (var e = z.CreateEntry(name).Open()) e.Write(new byte[] { 1, 2, 3 });
        return s.ToArray();
    }
    static string Sha(byte[] b) => Convert.ToHexString(SHA256.HashData(b));

    [Fact]
    public void VerifiedZipReturnsDriver()
    {
        var zip = Zip("driver_playstation_vr2.dll");
        Assert.Equal(new byte[] { 1, 2, 3 }, DriverFiles.FromVerifiedZip(zip, Sha(zip).ToLowerInvariant()));
    }

    [Fact]
    public void ChangedOrIncompleteZipIsRejected()
    {
        var zip = Zip("driver_playstation_vr2.dll");
        var hash = Sha(zip);
        zip[zip.AsSpan().IndexOf("driver_"u8) + "driver_playstation_vr2.dll".Length] ^= 1;   // Inhalt aendern, Archiv bleibt lesbar
        Assert.Throws<InvalidDataException>(() => DriverFiles.FromVerifiedZip(zip, hash));
        var other = Zip("fremd.dll");
        Assert.Throws<InvalidDataException>(() => DriverFiles.FromVerifiedZip(other, Sha(other)));
    }

    [Fact]
    public async Task SecondSwapIsRefusedWhileOneRuns()
    {
        var gate = new TaskCompletionSource();
        var first = DriverFiles.Exclusive(() => gate.Task);
        bool ran = false;
        await Assert.ThrowsAsync<InvalidOperationException>(() => DriverFiles.Exclusive(() => { ran = true; return Task.CompletedTask; }));
        Assert.False(ran);
        gate.SetResult();
        await first;
        await DriverFiles.Exclusive(() => Task.CompletedTask);   // danach wieder frei
    }
}
