using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;

namespace FramePacer.Core;

/// <summary>Absicherungen beim Treibertausch, ohne Windows-Abhaengigkeiten (einzeln testbar).</summary>
public static class DriverFiles
{
    static readonly SemaphoreSlim Busy = new(1, 1);

    /// <summary>Gibt den Treiber nur aus einem Paket mit genau der erwarteten Pruefsumme heraus.</summary>
    public static byte[] FromVerifiedZip(byte[] zip, string expectedSha256)
    {
        if (!Convert.ToHexString(SHA256.HashData(zip)).Equals(expectedSha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Treiberpaket passt nicht zur erwarteten Prüfsumme – nicht eingesetzt, der bisherige Treiber bleibt.");
        using var archive = new ZipArchive(new MemoryStream(zip));
        var entry = archive.GetEntry("driver_playstation_vr2.dll") ?? throw new InvalidDataException("Treiber im Paket nicht gefunden.");
        using var content = entry.Open();
        var bytes = new MemoryStream();
        content.CopyTo(bytes);
        return bytes.ToArray();
    }

    /// <summary>Immer nur ein Treibertausch gleichzeitig; ein zweiter Aufruf wird abgewiesen.</summary>
    public static async Task Exclusive(Func<Task> swap)
    {
        if (!await Busy.WaitAsync(0)) throw new InvalidOperationException("Ein Treibertausch läuft bereits.");
        try { await swap(); }
        finally { Busy.Release(); }
    }
}
