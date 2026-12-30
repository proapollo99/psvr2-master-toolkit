using System.IO;
using FramePacer.App;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

[Collection("Pfade")]
public sealed class MenuTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "psvr2tools-menu-" + Guid.NewGuid().ToString("N"));

    public MenuTests() { Directory.CreateDirectory(Path.Combine(_dir, "FoveatedModul", "bin")); Paths.RootOverride = _dir; }
    public void Dispose() { Paths.RootOverride = null; try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void Standard_blendet_nur_Erweitert_und_Experimentell_aus()
    {
        Assert.False(MainWindow.NavVisible("Erweiterte Einstellungen", false));
        Assert.False(MainWindow.NavVisible("Experimentell", false));
        Assert.True(MainWindow.NavVisible("Start", false));
        Assert.True(MainWindow.NavVisible("Experimentell", true));
    }

    [Fact]
    public void Foveated_Entfernen_traegt_immer_aus_und_stellt_ein_vorhandenes_Original_her()
    {
        var list = Path.Combine(Paths.ModulBin, "psvr2_foveated_openvr_games.txt");
        var gone = Path.Combine(_dir, "weg");
        var noOrig = Directory.CreateDirectory(Path.Combine(_dir, "ohne")).FullName;
        var full = Directory.CreateDirectory(Path.Combine(_dir, "mit")).FullName;
        File.WriteAllText(Path.Combine(noOrig, "openvr_api.dll"), "steam");
        File.WriteAllText(Path.Combine(full, "openvr_api.dll"), "modul");
        File.WriteAllText(Path.Combine(full, "openvr_api_orig.dll"), "original");
        File.WriteAllLines(list, new[] { gone, noOrig, full });

        Assert.True(Foveated.UninstallOpenVr(gone));
        Assert.False(Foveated.UninstallOpenVr(noOrig));
        Assert.True(Foveated.UninstallOpenVr(full));

        Assert.Empty(Foveated.KnownOpenVrGames());
        Assert.Equal("steam", File.ReadAllText(Path.Combine(noOrig, "openvr_api.dll")));
        Assert.Equal("original", File.ReadAllText(Path.Combine(full, "openvr_api.dll")));
    }

    [Fact]
    public void Foveated_Installation_laesst_bei_Kopierfehler_das_Original_stehen()
    {
        Assert.False(File.Exists(Foveated.ProxyDll));   // ohne gebautes Modul schlaegt das Kopieren fehl
        var game = Directory.CreateDirectory(Path.Combine(_dir, "spiel")).FullName;
        var dll = new byte[0x46];
        dll[0x3C] = 0x40; dll[0x44] = 0x64; dll[0x45] = 0x86;   // PE-Kopf: 64 Bit
        File.WriteAllBytes(Path.Combine(game, "openvr_api.dll"), dll);

        Assert.ThrowsAny<IOException>(() => Foveated.InstallOpenVr(game));

        Assert.Equal(dll, File.ReadAllBytes(Path.Combine(game, "openvr_api.dll")));
        Assert.False(File.Exists(Path.Combine(game, "openvr_api_orig.dll")));
    }
}
