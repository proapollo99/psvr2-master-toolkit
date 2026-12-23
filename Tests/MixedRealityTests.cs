using System.Globalization;
using System.IO;
using FramePacer.Core;
using Xunit;

namespace FramePacer.Tests;

/// <summary>Arbeitet nur in einem Temp-Ordner: weder die echte MR-Einstellungsdatei noch die Registry werden angefasst.</summary>
[Collection("Pfade")]
public sealed class MixedRealityTests : IDisposable
{
    readonly string _dir = Path.Combine(Path.GetTempPath(), "psvr2mr-test-" + Guid.NewGuid().ToString("N"));

    public MixedRealityTests() { Directory.CreateDirectory(_dir); MixedReality.DirOverride = _dir; }
    public void Dispose() { MixedReality.BeforeCommit = null; MixedReality.DirOverride = null; try { Directory.Delete(_dir, true); } catch { } }

    [Fact]
    public void WithKey_ErsetztBestehendenSchluesselUndBehaeltRest()
    {
        var t = "# Kommentar\r\nenabled = true # an\r\nmode = box\r\n[region1]\r\nenabled = false\r\n";
        var r = MixedReality.WithKey(t, "enabled", "false");
        Assert.Equal("# Kommentar\r\nenabled = false\r\nmode = box\r\n[region1]\r\nenabled = false\r\n", r);
    }

    [Fact]
    public void WithKey_FuegtVorDemErstenAbschnittEin()
    {
        var r = MixedReality.WithKey("mode = box\n[region1]\nx = 1\n", "allowed_apps", "a.exe");
        Assert.Equal("mode = box\nallowed_apps = a.exe\n[region1]\nx = 1\n", r);
    }

    [Fact]
    public void WithKey_LeereDatei()
    {
        Assert.Equal("enabled = true\n", MixedReality.WithKey("", "enabled", "true"));
        Assert.Equal("mode = box\nenabled = true\n", MixedReality.WithKey("mode = box\n", "enabled", "true"));
    }

    [Fact]
    public void Get_LiestNurVorDemErstenAbschnitt()
    {
        var t = "enabled = false\n[region1]\nallowed_apps = x.exe\n";
        Assert.Equal("false", MixedReality.Get("enabled", t));
        Assert.Null(MixedReality.Get("allowed_apps", t));
    }

    [Fact]
    public void Freigabeliste_RundeUndDoppelte()
    {
        MixedReality.Set("allowed_apps", "B.exe; a.exe, b.EXE");
        Assert.Equal(new[] { "B.exe", "a.exe", "b.EXE" }, MixedReality.Allowed());
        MixedReality.Disallow("b.exe");
        Assert.Equal(new[] { "a.exe" }, MixedReality.Allowed());
        MixedReality.Set("allowed_apps", "*");   // "*" = alle Spiele, keine einzelne Eintragung
        Assert.Empty(MixedReality.Allowed());
    }

    [Fact]
    public void Aktiv_StandardAn_Schalter()
    {
        Assert.True(MixedReality.Active);          // keine Datei
        MixedReality.Active = false;
        Assert.False(MixedReality.Active);
        MixedReality.Active = true;
        Assert.True(MixedReality.Active);
        Assert.False(File.Exists(MixedReality.Ini + ".neu"));
    }

    [Fact]
    public void Status_VeraltetOderKaputtIstNull()
    {
        var f = Path.Combine(_dir, "mr_status.ini");
        Assert.Null(MixedReality.ReadStatus());
        File.WriteAllText(f, $"time_utc = {DateTimeOffset.UtcNow.ToUnixTimeSeconds() - 60}\nstate = active\n");
        Assert.Null(MixedReality.ReadStatus());
        File.WriteAllText(f, $"time_utc = {DateTimeOffset.UtcNow.ToUnixTimeSeconds()}\napp = Spiel.exe\nstate = active\nfps = 89.5\nregions = 2\n");
        var s = MixedReality.ReadStatus();
        Assert.Equal("Spiel.exe", s.App);
        Assert.Equal(89.5, s.Fps);
        Assert.Equal(2, s.Regions);
    }

    // ---------------------------------------------------------------- Eigene Formen
    const string Datei = "# Kopf\nschema_version = 1\nallowed_apps = a.exe\n\n[region1]\ntype = window   # altes Fenster\nx = 0.5\n\n# vor Region 2\n[region2]\ntype = custom\nenabled = true\nx = 0,25\nwidth = 0.2\npoints = -0.5,-0.5; 0.5,-0.5; 0,0.5   # Dreieck\n\n[region4]\ntype = custom\npoints = 1,1; 2,2\nx = 7\nwidth = 0\nheight = abc\ninvert = true\n";
    const string Sechseck = "0.000,-0.500; 0.500,-0.250; 0.500,0.250; 0.000,0.500; -0.500,0.250; -0.500,-0.250";

    [Fact]
    public void Kalibrierung_aus_dem_Treiberprotokoll()
    {
        string Kopf(int c) => $"x [Info] - playstation_vr2: Loaded calibration for camera {c} from ShareManager: fx=381.3, fy=381.3, cx=506.3, cy=503.5";
        string Teil(int c, string t, string v) => $"x [Info] - playstation_vr2: CALIBDUMP cam={c} p{t}: {v} 2 3 4 5 6 7 8 9 -5.01e-06";
        var log = new[] { Kopf(0), Teil(0, "0-9", "1"), Teil(0, "10-19", "1"), Kopf(1), Teil(1, "0-9", "9"), Teil(1, "10-19", "1"), Teil(1, "0-9", "7") };
        var text = MixedReality.CalibrationFromLog(log);
        Assert.StartsWith("cam0 = 381.3 381.3 506.3 503.5 1 2 3", text);
        Assert.Contains("\ncam1 = 381.3 381.3 506.3 503.5 7 2 3", text);      // die letzte Meldung gilt
        Assert.Equal(24, text.Split('\n')[0].Split(' ').Length - 2);
        Assert.Null(MixedReality.CalibrationFromLog(log.Take(5)));             // zweite Kamera unvollständig
        var datei = Path.Combine(_dir, "vrserver.txt");
        File.WriteAllLines(datei, log.Take(2));
        MixedReality.UpdateCalibration(datei);
        Assert.False(MixedReality.HasCalibration);
        File.WriteAllLines(datei, log);
        MixedReality.UpdateCalibration(datei);
        Assert.True(MixedReality.HasCalibration);
    }

    void Schreibe(string t) => File.WriteAllText(MixedReality.Ini, t);

    [Fact]
    public void Lesen_MehrereAbschnitteUngueltigesWirdKorrigiert()
    {
        Schreibe(Datei);
        var l = MixedReality.CustomRegions();
        Assert.Equal(new[] { 2, 4 }, l.Select(r => r.Id));           // das Fenster in region1 zaehlt nicht
        Assert.Equal(0.25, l[0].X);                                   // Komma-Dezimal wie im Layer
        Assert.Equal(0.2, l[0].Width);
        Assert.Equal(new[] { (-0.5, -0.5), (0.5, -0.5), (0.0, 0.5) }, l[0].Points);
        Assert.Equal(CustomRegion.Hexagon, l[1].Points);              // ungueltige points (2 Punkte) -> Sechseck
        Assert.Equal(1.0, l[1].X);                                    // 7 -> auf 1 begrenzt
        Assert.Equal(0.01, l[1].Width);                               // 0 -> Mindestgroesse
        Assert.Equal(0.3, l[1].Height);                               // "abc" ignoriert, Standard bleibt
        Assert.True(l[1].Invert);
    }

    [Fact]
    public void Schreiben_ErsetztNurEigenenAbschnitt()
    {
        Schreibe(Datei);
        var r = MixedReality.CustomRegions().Single(c => c.Id == 2);
        r.X = 0.75; r.Invert = true; r.Points = CustomRegion.Hexagon.ToList();
        Assert.Equal(2, MixedReality.SaveCustom(r));
        // Hauptschluessel, Kommentare, Fenster und region4 bleiben Zeichen fuer Zeichen; region2 wird ersetzt, region_list kommt dazu.
        Assert.Equal("# Kopf\nschema_version = 1\nallowed_apps = a.exe\n\nregion_list = true\n[region1]\ntype = window   # altes Fenster\nx = 0.5\n\n# vor Region 2\n[region2]\ntype = custom\nenabled = true\nx = 0.750\nwidth = 0.200\npoints = " + Sechseck + " # Dreieck\ninvert = true\ny = 0.500\nheight = 0.300\nfeather = 0.030\nanchor = view\nanchor_req = 0\nanchor_dist = 1.000\n\n[region4]\ntype = custom\npoints = 1,1; 2,2\nx = 7\nwidth = 0\nheight = abc\ninvert = true\n",
            File.ReadAllText(MixedReality.Ini));
        Assert.False(File.Exists(MixedReality.Ini + ".neu"));
    }

    [Fact]
    public void Fixieren_WirdGelesenKorrigiertUndGeschrieben()
    {
        Schreibe("[region1]\ntype = custom\nanchor = world\nanchor_req = 7\nanchor_dist = 99\n[region2]\ntype = custom\nanchor = quatsch\nanchor_req = -3\n");
        var l = MixedReality.CustomRegions();
        Assert.True(l[0].World);
        Assert.Equal(7, l[0].AnchorReq);
        Assert.Equal(20, l[0].AnchorDist);                            // Grenze wie im Layer
        Assert.False(l[1].World);                                     // Unsinn ignoriert
        Assert.Equal(0, l[1].AnchorReq);
        l[1].World = true; l[1].AnchorReq = 8; l[1].AnchorDist = 2.5;
        MixedReality.SaveCustom(l[1]);
        var text = File.ReadAllText(MixedReality.Ini);
        Assert.Contains("anchor = world", text);
        Assert.Contains("anchor_req = 8", text);
        Assert.Contains("anchor_dist = 2.500", text);
        Assert.Equal(7, MixedReality.CustomRegions().Single(c => c.Id == 1).AnchorReq);   // Nachbar unveraendert
    }

    [Fact]
    public void ZweiterSchreiber_ZwischenLesenUndSchreiben_GehtNichtVerloren()
    {
        Schreibe("allowed_apps = a.exe\n[region1]\ntype = custom\nanchor_req = 1\n");
        int n = 0;
        MixedReality.BeforeCommit = () =>   // die Demo fixiert genau jetzt neu und aendert eine Freigabe
        {
            if (n++ == 0) File.WriteAllText(MixedReality.Ini, "allowed_apps = b.exe\n[region1]\ntype = custom\nanchor_req = 5\n");
        };
        var r = MixedReality.CustomRegions().Single();
        r.X = 0.9;
        MixedReality.SaveCustom(r);
        var text = File.ReadAllText(MixedReality.Ini);
        Assert.Contains("allowed_apps = b.exe", text);                // Aenderung des anderen Schreibers bleibt
        Assert.Contains("anchor_req = 5", text);                      // und die neuere Nummer wird nicht zurueckgedreht
        Assert.Contains("x = 0.900", text);
        Assert.Equal(2, n);                                           // genau ein Neuberechnen
    }

    [Fact]
    public void AlteAnforderungsnummer_DrehtDieNeuereNichtZurueck()
    {
        Schreibe("[region1]\ntype = custom\nanchor = world\nanchor_req = 9\n");
        var r = MixedReality.CustomRegions().Single();
        r.AnchorReq = 2;
        MixedReality.SaveCustom(r);
        Assert.Equal(9, MixedReality.CustomRegions().Single().AnchorReq);
    }

    [Fact]
    public void GesperrteDatei_FuehrtNieZumUeberschreibenMitLeererDatei()
    {
        Schreibe(Datei);
        using (new FileStream(MixedReality.Ini, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            Assert.Throws<InvalidOperationException>(() => MixedReality.Set("enabled", "false"));
            Assert.Throws<InvalidOperationException>(() => MixedReality.RemoveRegion(2));
        }
        Assert.Equal(Datei, File.ReadAllText(MixedReality.Ini));
    }

    [Fact]
    public void Neu_NimmtKleinsteFreieNummer_SetztRegionListe_UndFormatIstInvariant()
    {
        Schreibe("[region1]\ntype = window\n[region3]\ntype = box\n");
        var alt = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");
            Assert.Equal(2, MixedReality.SaveCustom(new CustomRegion()));
        }
        finally { CultureInfo.CurrentCulture = alt; }
        Assert.Equal("region_list = true\n[region1]\ntype = window\n[region3]\ntype = box\n\n[region2]\ntype = custom\nenabled = true\ninvert = false\nx = 0.500\ny = 0.500\nwidth = 0.400\nheight = 0.300\nfeather = 0.030\npoints = " + Sechseck + "\nanchor = view\nanchor_req = 0\nanchor_dist = 1.000\n",
            File.ReadAllText(MixedReality.Ini));
        Assert.Equal(new[] { 2 }, MixedReality.CustomRegions().Select(c => c.Id));
    }

    [Fact]
    public void Neu_DieSiebzehnteWirdAbgelehnt_DateiBleibt()
    {
        var voll = "region_list = true\n" + string.Concat(Enumerable.Range(1, 16).Select(i => $"[region{i}]\ntype = window\n"));
        Schreibe(voll);
        var ex = Assert.Throws<InvalidOperationException>(() => MixedReality.SaveCustom(new CustomRegion()));
        Assert.Contains("16", ex.Message);
        Assert.Equal(voll, File.ReadAllText(MixedReality.Ini));
    }

    [Fact]
    public void Schreiben_FremdeFormWirdNichtUeberschrieben()
    {
        Schreibe(Datei);
        Assert.Throws<InvalidOperationException>(() => MixedReality.SaveCustom(new CustomRegion { Id = 1 }));
        Assert.Equal(Datei, File.ReadAllText(MixedReality.Ini));
    }

    [Fact]
    public void Loeschen_EntferntNurDenEinenAbschnitt_RegionListeBleibt()
    {
        Schreibe(Datei);
        MixedReality.RemoveRegion(2);
        Assert.Equal("# Kopf\nschema_version = 1\nallowed_apps = a.exe\n\nregion_list = true\n[region1]\ntype = window   # altes Fenster\nx = 0.5\n\n# vor Region 2\n\n[region4]\ntype = custom\npoints = 1,1; 2,2\nx = 7\nwidth = 0\nheight = abc\ninvert = true\n",
            File.ReadAllText(MixedReality.Ini));
        MixedReality.RemoveRegion(4);
        MixedReality.RemoveRegion(9);   // nicht vorhanden: nichts passiert
        Assert.Equal("true", MixedReality.Get("region_list"));          // auch ohne eigene Form bleibt die Liste gueltig
        Assert.Empty(MixedReality.CustomRegions());
        Assert.Contains("[region1]", File.ReadAllText(MixedReality.Ini));
    }

    [Fact]
    public void Punkte_RundlaufUndUngueltige()
    {
        var p = new List<(double X, double Y)> { (-0.5, 0.125), (0.5, -0.333), (0, 0) };
        Assert.Equal("-0.500,0.125; 0.500,-0.333; 0.000,0.000", MixedReality.PointsText(p));
        Assert.Equal(p, MixedReality.ParsePoints(MixedReality.PointsText(p)));
        Assert.NotNull(MixedReality.ParsePoints("0,0; 1,0; 0,1;"));       // Semikolon am Ende erlaubt
        Assert.Null(MixedReality.ParsePoints("0,0; 1,0"));               // weniger als 3
        Assert.Null(MixedReality.ParsePoints(string.Join(";", Enumerable.Repeat("0,0", 17))));
        Assert.Null(MixedReality.ParsePoints("0,0; 1,0; x,1"));          // kein Zahlenpaar
        Assert.Null(MixedReality.ParsePoints("0,0; 1,0; 0,1,2"));
        Assert.Null(MixedReality.ParsePoints(""));
        Assert.Equal(16, MixedReality.ParsePoints(string.Join(";", Enumerable.Repeat("0.1,0.2", 16))).Count);
    }

    // ---------------------------------------------------------------- Freihand-Strich
    [Fact]
    public void Strich_KreisWirdVereinfachtUndPasst()
    {
        var kreis = Enumerable.Range(0, 200).Select(i => (X: 0.5 + 0.2 * Math.Cos(i * 2 * Math.PI / 200), Y: 0.4 + 0.15 * Math.Sin(i * 2 * Math.PI / 200))).ToList();
        Assert.True(MixedReality.FromStroke(kreis, out var r));
        Assert.InRange(r.Points.Count, 8, 16);
        Assert.Equal(0.5, r.X, 2); Assert.Equal(0.4, r.Y, 2);
        Assert.Equal(0.4, r.Width, 2); Assert.Equal(0.3, r.Height, 2);
        Assert.All(r.Points, p => { Assert.InRange(p.X, -0.5, 0.5); Assert.InRange(p.Y, -0.5, 0.5); });
    }

    [Fact]
    public void Strich_RueckwegWirdVerworfen()
    {
        // Rechteck, der letzte Punkt liegt wieder am Start (Rueckweg): bleiben 4 Ecken, Zwischenpunkte der Kanten fallen weg
        var s = new List<(double X, double Y)> { (0.2, 0.2), (0.4, 0.2), (0.6, 0.2), (0.6, 0.5), (0.6, 0.8), (0.4, 0.8), (0.2, 0.8), (0.2, 0.21) };
        Assert.True(MixedReality.FromStroke(s, out var r));
        Assert.Equal(4, r.Points.Count);
        Assert.Equal(0.4, r.Width, 3); Assert.Equal(0.6, r.Height, 3);
    }

    [Fact]
    public void Strich_ZuKleinZuKurzOderUngueltigWirdAbgelehnt()
    {
        Assert.False(MixedReality.FromStroke(new List<(double X, double Y)> { (0.5, 0.5), (0.52, 0.5) }, out var r)); Assert.Null(r);
        Assert.False(MixedReality.FromStroke(Enumerable.Repeat((0.5, 0.5), 50).ToList(), out _));                          // Klecks
        Assert.False(MixedReality.FromStroke(new List<(double X, double Y)> { (0.1, 0.1), (0.9, 0.1), (double.NaN, 0.5) }, out _));
        Assert.False(MixedReality.FromStroke(new List<(double X, double Y)> { (0.1, 0.5), (0.5, 0.5), (0.9, 0.5) }, out _)); // flache Linie
        Assert.False(MixedReality.FromStroke(null, out _));
    }

    [Fact]
    public void Strich_ZickzackHoechstens16Punkte()
    {
        foreach (var amp in new[] { 0.05, 0.3 })
        {
            var z = Enumerable.Range(0, 120).Select(i => (X: 0.1 + 0.8 * i / 119.0, Y: 0.5 + (i % 2 == 0 ? -amp : amp))).ToList();
            if (MixedReality.FromStroke(z, out var r)) Assert.InRange(r.Points.Count, 3, 16);   // abgelehnt ist auch erlaubt, nie mehr als 16
        }
    }
}
