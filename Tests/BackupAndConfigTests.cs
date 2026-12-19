using System.IO;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

/// <summary>Alle Tests arbeiten in einem eigenen Temp-Ordner – die echte Installation und SteamVR bleiben unberuehrt.</summary>
[Collection("Pfade")]
public sealed class BackupAndConfigTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "psvr2tools-test-" + Guid.NewGuid().ToString("N"));
    string Settings => Path.Combine(_dir, "steamvr.vrsettings");

    public BackupAndConfigTests()
    {
        Directory.CreateDirectory(_dir);
        Paths.RootOverride = _dir;
        SteamVr.SettingsFileOverride = Settings;
        SteamVr.RunningOverride = false;   // nie in ein echtes, laufendes SteamVR schreiben
    }

    public void Dispose()
    {
        Paths.RootOverride = null;
        SteamVr.SettingsFileOverride = null;
        SteamVr.RunningOverride = null;
        try { Directory.Delete(_dir, true); } catch { }
    }

    [Fact]
    public void Read_GueltigeDatei()
    {
        File.WriteAllText(Settings, "{ \"steamvr\": { \"supersampleScale\": 1, \"supersampleManualOverride\": true } }");
        var cfg = VrConfig.Read();
        Assert.Equal(1.0, VrConfig.GlobalScale(cfg));
    }

    [Fact]
    public void Read_WartetWennSteamVrGeradeSchreibt()
    {
        File.WriteAllText(Settings, "");   // SteamVR hat die Datei gerade geleert
        var writer = Task.Run(async () => { await Task.Delay(500); File.WriteAllText(Settings, "{ \"power\": { \"turnOffScreensTimeout\": 5 } }"); });
        var cfg = VrConfig.Read();
        writer.Wait();
        Assert.Equal(5.0, VrConfig.Num(VrConfig.Section(cfg, "power"), "turnOffScreensTimeout"));
    }

    [Fact]
    public void Read_DateiFehlt_LeereEinstellungen()
    {
        var cfg = VrConfig.Read();   // SteamVR noch nie gestartet
        Assert.Empty(cfg);
        Assert.Null(VrConfig.GlobalScale(cfg));
    }

    [Fact]
    public void SteamOrdner_Existiert()
    {
        // Registry kann veraltet sein – gefundener Ordner muss existieren, sofern Steam installiert ist
        if (Directory.Exists(@"C:\Program Files (x86)\Steam")) Assert.True(Directory.Exists(SteamVr.SteamPath), SteamVr.SteamPath);
    }

    [Fact]
    public void Read_DauerhaftLeer_GibtVerstaendlicheMeldung()
    {
        File.WriteAllText(Settings, "");
        var ex = Assert.Throws<InvalidOperationException>(() => VrConfig.Read());
        Assert.Contains("steamvr.vrsettings", ex.Message);
    }

    [Fact]
    public void Read_Abgeschnitten_GibtVerstaendlicheMeldung()
    {
        File.WriteAllText(Settings, "{ \"steamvr\": { \"supersampleScale\": ");
        Assert.Throws<InvalidOperationException>(() => VrConfig.Read());
    }

    [Fact]
    public void Num_GanzzahlUndKommazahl()
    {
        File.WriteAllText(Settings, "{ \"a\": { \"i\": 90, \"d\": 1.5 } }");
        var a = VrConfig.Section(VrConfig.Read(), "a");
        Assert.Equal(90.0, VrConfig.Num(a, "i"));
        Assert.Equal(1.5, VrConfig.Num(a, "d"));
        a["x"] = 120;   // im Code als int gesetzt (frueher: "Int32 cannot be converted to Double")
        Assert.Equal(120.0, VrConfig.Num(a, "x"));
    }

    [Fact]
    public void Sicherung_LeereSteamVrDatei_WirdNichtGesichert()
    {
        File.WriteAllText(Settings, "");
        var dir = Backups.Create("test");
        Assert.False(File.Exists(Path.Combine(dir, "steamvr.vrsettings")));
    }

    [Fact]
    public void Sicherung_GueltigeSteamVrDatei_WirdGesichert()
    {
        File.WriteAllText(Settings, "{ \"steamvr\": {} }");
        var dir = Backups.Create("test");
        Assert.Equal("{ \"steamvr\": {} }", File.ReadAllText(Path.Combine(dir, "steamvr.vrsettings")));
        var b = Backups.List().Single();
        Assert.True(b.HasVr);
        Assert.True(b.CanRestore);
    }

    [Fact]
    public void Ausrichtungssicherung_IstZurueckspielbar()
    {
        var d = Path.Combine(Paths.Backups, "2026-12-01_10-00-00-000_ausrichtung");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, Backups.ChaperoneName), "{}");
        var b = Backups.List().Single();
        Assert.True(b.HasChaperone);
        Assert.True(b.CanRestore);
        Assert.Contains("Raum-Ausrichtung", b.Content);
    }

    [Fact]
    public void LeereSicherung_IstNichtZurueckspielbar()
    {
        var d = Path.Combine(Paths.Backups, "2026-12-01_10-00-00-000_windows");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "steamvr.vrsettings"), "");
        Assert.False(Backups.List().Single().CanRestore);
    }

    [Fact]
    public void Aufraeumen_BehaeltNeuesteUndTreiberSicherungen()
    {
        var t0 = new DateTime(2026, 11, 1, 12, 0, 0);
        void Mk(int i, string reason)
        {
            var d = Path.Combine(Paths.Backups, $"{t0.AddMinutes(i):yyyy-MM-dd_HH-mm-ss-fff}_{reason}");
            Directory.CreateDirectory(d);
            File.WriteAllText(Path.Combine(d, "x.txt"), "x");
        }
        for (int i = 0; i < 40; i++) Mk(i, "ausrichtung");
        // aelteste SteamVR-Sicherung = Ursprungsstand: bleibt immer
        var first = Path.Combine(Paths.Backups, $"{t0.AddMinutes(-60):yyyy-MM-dd_HH-mm-ss-fff}_profil-120");
        Directory.CreateDirectory(first); File.WriteAllText(Path.Combine(first, "steamvr.vrsettings"), "{}");
        for (int i = 100; i < 300; i++) Mk(i, "optimal-grund");
        Mk(1, "vor-toolkit-wiederherstellung");

        int removed = Backups.Prune();

        var left = Backups.List();
        Assert.Equal(20 + 50, removed);
        Assert.Equal(Backups.KeepAusrichtung, left.Count(b => b.Reason == "ausrichtung"));
        Assert.Equal(Backups.KeepOther, left.Count(b => b.Reason == "optimal-grund"));
        Assert.Contains(left, b => b.Reason == "vor-toolkit-wiederherstellung");
        Assert.Contains(left, b => b.Reason == "profil-120");
        // die neuesten bleiben
        Assert.Contains(left, b => b.Reason == "ausrichtung" && b.Time == t0.AddMinutes(39));
        Assert.DoesNotContain(left, b => b.Reason == "ausrichtung" && b.Time == t0);
        Assert.Equal(0, Backups.Prune());
    }

    [Fact]
    public async Task Zurueckspielen_WindowsSicherungLeer_KlareMeldung()
    {
        var d = Path.Combine(Paths.Backups, "2026-12-01_10-00-00-000_windows");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "windows.json"), "null");
        var b = Backups.List().Single();
        var ex = await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.Restore(b));
        Assert.Contains("beschädigt", ex.Message);
    }

    [Fact]
    public async Task Zurueckspielen_SichertAktuellenStandVorher()
    {
        File.WriteAllText(Settings, "{ \"stand\": { \"x\": 2 } }");
        var d = Path.Combine(Paths.Backups, "2026-12-01_10-00-00-000_profil");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "steamvr.vrsettings"), "{ \"stand\": { \"x\": 1 } }");
        await Backups.Restore(Backups.List().Single());
        Assert.Contains("\"x\": 1", File.ReadAllText(Settings));
        var pre = Backups.List().Single(b => b.Reason == "vor-wiederherstellung");
        Assert.Contains("\"x\": 2", File.ReadAllText(Path.Combine(pre.Folder, "steamvr.vrsettings")));
    }

    [Fact]
    public async Task Zurueckspielen_BeschaedigteSicherung_AendertNichts()
    {
        File.WriteAllText(Settings, "{ \"stand\": 2 }");
        var d = Path.Combine(Paths.Backups, "2026-12-01_10-00-00-000_profil");
        Directory.CreateDirectory(d);
        File.WriteAllText(Path.Combine(d, "steamvr.vrsettings"), "{ kaputt");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Backups.Restore(Backups.List().Single()));
        Assert.Equal("{ \"stand\": 2 }", File.ReadAllText(Settings));
    }

    [Fact]
    public void GleichzeitigeAenderungen_GehenNichtVerloren()
    {
        File.WriteAllText(Settings, "{ \"t\": {} }");
        Parallel.For(0, 20, i => VrConfig.Update("test", c => VrConfig.Section(c, "t", true)["k" + i] = i));
        var t = VrConfig.Section(VrConfig.Read(), "t");
        Assert.Equal(20, t.Count);
    }

    [Fact]
    public void Umbenennung_UebernimmtAlteDateien_OhneUeberschreiben()
    {
        File.WriteAllText(Path.Combine(_dir, "FramePacer.log"), "alt-log");
        File.WriteAllText(Path.Combine(_dir, "PSVR2-Tools.json"), "{ \"TestVoice\": false }");
        Assert.Equal(2, Paths.MigrateOldNames());
        Assert.Equal("alt-log", File.ReadAllText(Paths.LogFile));
        Assert.False(File.Exists(Path.Combine(_dir, "FramePacer.log")));
        Assert.Contains("TestVoice", File.ReadAllText(Paths.SettingsFile));

        // Zweiter Lauf: neue Datei existiert -> alte bleibt liegen, neue unveraendert
        File.WriteAllText(Path.Combine(_dir, "FramePacer.log"), "noch-aelter");
        Assert.Equal(0, Paths.MigrateOldNames());
        Assert.Equal("alt-log", File.ReadAllText(Paths.LogFile));
        Assert.True(File.Exists(Path.Combine(_dir, "FramePacer.log")));
    }
}

public class GameApiDetectTests
{
    [Fact]
    public void Detect_findet_OpenVR_OpenXR_und_Hauptexe()
    {
        var d = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(d, "game.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(d, "UnityCrashHandler64.exe"), new byte[500]);
            File.WriteAllBytes(Path.Combine(d, "openxr_loader.dll"), new byte[1]);
            File.WriteAllBytes(Path.Combine(d, "openvr_api64.dll"), new byte[1]);   // andere Datei: kein ersetzbares OpenVR
            var a = FramePacer.Core.Foveated.Detect(d);
            Assert.True(a.OpenXr); Assert.False(a.OpenVr);
            Assert.Equal("game.exe", Path.GetFileName(a.Exe));
            Assert.Equal("OpenXR", a.Text);
            Assert.False(FramePacer.Core.Foveated.Detect(Path.Combine(d, "fehlt")).Known);
        }
        finally { Directory.Delete(d, true); }
    }

    [Fact]
    public void Detect_ueberspringt_AntiCheat_Starter_aber_nicht_Namen_mit_eac()
    {
        var d = Directory.CreateTempSubdirectory().FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(d, "Peacekeeper.exe"), new byte[100]);
            File.WriteAllBytes(Path.Combine(d, "start_protected_game.exe"), new byte[500]);
            File.WriteAllBytes(Path.Combine(d, "openvr_api.dll"), new byte[1]);
            var a = FramePacer.Core.Foveated.Detect(d);
            Assert.Equal("Peacekeeper.exe", Path.GetFileName(a.Exe));
            Assert.True(a.OpenVr);
            Assert.False(FramePacer.Core.Foveated.IsOnForGame(a));
            File.WriteAllBytes(Path.Combine(d, "openvr_api_orig.dll"), new byte[1]);
            Assert.True(FramePacer.Core.Foveated.IsOnForGame(a));
        }
        finally { Directory.Delete(d, true); }
    }

    [Theory]
    [InlineData("system.generated.arizonasunshine2.exe", "arizonasunshine2.exe", false)]
    [InlineData("system.generated.openxr.unity application.beat saber.exe", "beat saber.exe", true)]
    [InlineData("system.generated.openxr.the7thguestvr.the7thguestvr-win64-shipping.exe", "the7thguestvr-win64-shipping.exe", true)]
    public void ParseKey_liefert_Programmname_und_API(string key, string exe, bool xr)
        => Assert.Equal((exe, xr), FramePacer.Core.GameLocator.ParseKey(key));

    [Theory]
    [InlineData(@"D:\Lib\steamapps\common\Spiel\bin\x.exe", @"D:\Lib\steamapps\common\Spiel")]
    [InlineData(@"D:\Games\ACR\acr\Binaries\Win64\acr.exe", @"D:\Games\ACR")]
    [InlineData(@"D:\Games\Beat Saber\Beat Saber.exe", @"D:\Games\Beat Saber")]
    public void GameDir_findet_Spielwurzel(string exe, string dir)
        => Assert.Equal(dir, FramePacer.Core.GameLocator.GameDir(exe));

    [Fact]
    public void ParseKey_ignoriert_SteamApps() => Assert.Null(FramePacer.Core.GameLocator.ParseKey("steam.app.620980"));
}
