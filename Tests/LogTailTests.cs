using System.IO;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

public class LogTailTests
{
    [Fact]
    public void Halbe_Zeile_wartet_und_neue_Datei_beginnt_vorn()
    {
        var f = Path.GetTempFileName();
        try
        {
            long pos = 0;
            File.WriteAllText(f, "eins\nzw");
            Assert.Equal(new[] { "eins" }, HmdProbe.NewLines(f, ref pos));
            File.AppendAllText(f, "ei\n");
            Assert.Equal(new[] { "zwei" }, HmdProbe.NewLines(f, ref pos));
            File.WriteAllText(f, "neu\n");
            Assert.Equal(new[] { "neu" }, HmdProbe.NewLines(f, ref pos));
        }
        finally { File.Delete(f); }
    }
}
