using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using FramePacer.App.Controls;
using FramePacer.App.Pages;
using FramePacer.Core;

namespace FramePacer.App;

public partial class MainWindow : Window
{
    public sealed record NavEntry(string Group, string Icon, string Title, PageBase Page);
    readonly List<NavEntry> _nav;
    readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(3) };
    public static MainWindow Instance { get; private set; }

    public MainWindow()
    {
        InitializeComponent();
        // Version aus dem Programm selbst (csproj <Version>), nie von Hand
        TitleText.Text = Title = $"PSVR2 Master Toolkit  V{typeof(MainWindow).Assembly.GetName().Version.ToString(3)}";
        Instance = this;
        // Menue nach Zweck gegliedert: erst einstellen, dann pruefen/messen, zuletzt verwalten
        var groups = new (string Group, PageBase[] Pages)[]
        {
            ("Start",                    new PageBase[] { new OverviewPage(), new SetupPage(), new SystemPage() }),
            ("Einstellen",               new PageBase[] { new SteamVrPage(), new GamesPage() }),
            ("Erweiterte Einstellungen", new PageBase[] { new TuningPage(), new EyePage(), new FoveatedPage() }),
            ("Prüfen & Messen",          new PageBase[] { new AllInOnePage(), new HeadsetTestPage(), new ControllerPage(), new MeasurePage() }),
            ("Experimentell",            new PageBase[] { new MixedRealityPage(), new HandPage() }),
            ("Verwalten",                new PageBase[] { new BackupsPage(), new LogPage() }),
        };
        _nav = groups.SelectMany(g => g.Pages.Select(p => new NavEntry(g.Group, p.Icon, p.Title, p))).ToList();
        var view = new System.Windows.Data.ListCollectionView(_nav);
        view.GroupDescriptions.Add(new System.Windows.Data.PropertyGroupDescription(nameof(NavEntry.Group)));
        view.Filter = o => NavVisible(((NavEntry)o).Group, _advanced);
        _view = view;
        Nav.ItemsSource = view;
        SetAdvanced(AppSettings.Current.ShowAdvanced, false);
        _logHandler = e => { if (_closing) return; LastMsg.Text = $"{e.TimeText}  {e.Text}"; LastDot.Fill = Ui.LevelBrush(e.Level); };
        AppLog.Added += _logHandler;
        _timer.Tick += (_, _) => UpdateVrState();
        _timer.Start();
        UpdateVrState();
        Nav.SelectedIndex = 0;
        AppLog.Info($"PSVR2 Master Toolkit gestartet (Ordner {Paths.Root}).");
        var args = Environment.GetCommandLineArgs();
        if (!args.Any(a => a.StartsWith("--"))) _ = Task.Run(Backups.Prune);   // alte Sicherungen im Hintergrund aufraeumen
        DevRow.Children.Add(_hmd); DevRow.Children.Add(_left); DevRow.Children.Add(_right);
        if (!args.Any(a => a.StartsWith("--"))) Loaded += (_, _) => _ = DeviceLoop();
        if (args.Contains("--devtest")) Loaded += async (_, _) =>
        {
            // Geraetestatus einmal abfragen und protokollieren (liest nur)
            var s = await Task.Run(DeviceMonitor.Poll);
            ShowDevices(s);
            AppLog.Info($"DEV-TEST {s.Hmd.Name}={s.Hmd.State}/{s.Hmd.Detail} | {s.Left.Name}={s.Left.State}/{s.Left.Detail}/{s.Left.Battery} | {s.Right.Name}={s.Right.State}/{s.Right.Detail}/{s.Right.Battery}");
            await Task.Run(DeviceMonitor.Release);
            int dt = Array.IndexOf(args, "--devtest");
            if (dt + 1 < args.Length && !args[dt + 1].StartsWith("--")) { await SelfTest(args[dt + 1]); return; }
            await Task.Delay(300);
            Close();
        };
        if (args.Contains("--tkupdate")) Loaded += async (_, _) =>
        {
            // Eigenbau-Treiber ueber dieselbe Funktion wie der Knopf in der App einsetzen/aktualisieren
            try { var s0 = ToolkitGuard.Check(); AppLog.Info("TK-UPDATE vorher: " + s0.State + " / " + s0.Text); await ToolkitGuard.Reinstall(); var s1 = ToolkitGuard.Check(); AppLog.Info("TK-UPDATE nachher: " + s1.State + " / " + s1.Text); }
            catch (Exception ex) { AppLog.Bad("TK-UPDATE: " + ex.Message); }
            await Task.Delay(300); Close();
        };
        int vs = Array.IndexOf(args, "--vrset");   // --vrset Abschnitt Schluessel Zahl|true|false|loeschen (mit Sicherung, live)
        if (vs >= 0 && vs + 3 < args.Length) Loaded += async (_, _) =>
        {
            string sec = args[vs + 1], key = args[vs + 2], val = args[vs + 3];
            try
            {
                await Task.Run(() => VrConfig.Update($"vrset-{key}-{val}", c =>
                {
                    var x = VrConfig.Section(c, sec, true);
                    if (val == "loeschen") x.Remove(key);
                    else if (bool.TryParse(val, out var b)) x[key] = b;
                    else x[key] = int.Parse(val);
                }));
                AppLog.Ok($"VRSET {sec}/{key} = {val}");
            }
            catch (Exception ex) { AppLog.Bad("VRSET: " + ex.Message); }
            await Task.Delay(300); Close();
        };
        int sx = Array.IndexOf(args, "--stress");
        if (sx >= 0 && sx + 1 < args.Length) Loaded += async (_, _) => { await StressTest.Run(this, args[sx + 1]); Close(); };
        int st = Array.IndexOf(args, "--selftest");
        if (st >= 0 && st + 1 < args.Length) Loaded += async (_, _) => await SelfTest(args[st + 1]);
        int ct = Array.IndexOf(args, "--ctltest");
        if (ct >= 0) Loaded += async (_, _) =>
        {
            // Kurzer Controller-Test ohne Oberflaeche (liest nur): Ergebnis ins Protokoll
            int secs = ct + 1 < args.Length && int.TryParse(args[ct + 1], out var s) ? s : 8;
            try
            {
                var r = await new ControllerCheck().Run(secs, CancellationToken.None);
                AppLog.Info($"CTL-TEST {r.Seconds}s pausiert={r.PausedSeconds:F1}s Treiber(lost={r.DriverLost} jump={r.DriverJumps} bt={r.DriverDisconnects}) sync(neu={r.SyncRestarts} stabil={r.SyncStable}) spruenge={r.JumpsTotal} nachSync={r.JumpsAfterSync} Controller={r.Controllers.Count} Ereignisse={r.Events.Count} Adapter={string.Join("/", ControllerCheck.BluetoothAdapters())}");
                foreach (var c in r.Controllers)
                    AppLog.Info($"CTL {c.Name} idx={c.Index} model={c.Model} bat={c.Battery} verbunden={c.ConnectedPct:F1}% tracking={c.TrackedPct:F1}% bt={c.BtDropouts} track={c.TrackLosses} frozen={c.Freezes} jumps={c.Jumps} samples={c.Samples} state={c.StateText}");
                foreach (var e in r.Events.Take(20)) AppLog.Info($"CTL-EV {e.TimeText} {e.Device} {e.Kind} {e.Detail}");
            }
            catch (Exception ex) { AppLog.Bad("CTL-TEST " + ex.Message); }
            await Task.Delay(500);
            Close();
        };
        if (args.Contains("--wintest")) Loaded += async (_, _) =>
        {
            // Fensterknoepfe per Klick-Ereignis ausloesen und Zustand pruefen
            void Click(Button b) => b.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            var r = new List<string>();
            await Task.Delay(400);
            Click(MaxBtn); await Task.Delay(400); r.Add($"max={WindowState} glyph={(string)MaxBtn.Content == ""} pad={RootBorder.Padding.Left}");
            Click(MaxBtn); await Task.Delay(400); r.Add($"restore={WindowState} pad={RootBorder.Padding.Left}");
            Click(MinBtn); await Task.Delay(400); r.Add($"min={WindowState}");
            WindowState = WindowState.Normal; await Task.Delay(300);
            Click(TrayBtn); await Task.Delay(800); r.Add($"tray versteckt={!IsVisible} symbol={_tray?.Visible}");
            FromTray(); await Task.Delay(300); r.Add($"zurueck={IsVisible}");
            AppLog.Info("WIN-TEST " + string.Join(" | ", r));
            Click(CloseBtn);
        };
        if (args.Contains("--stbtest")) Loaded += async (_, _) =>
        {
            // Standby-Zeit wie per Knopf umstellen und zuruecksetzen, Live-Wert aus SteamVR pruefen
            string Live() { if (!VrLink.Acquire(out var e)) return "keine Verbindung " + e; try { return FramePacer.OpenVR.GetFloat("power", "turnOffScreensTimeout", out var er) + " s (Fehler " + er + ")"; } finally { VrLink.Release(); } }
            var before = VrConfig.Num(VrConfig.Section(VrConfig.Read(), "power"), "turnOffScreensTimeout") ?? 5;
            await Task.Run(() => VrConfig.Update("test-standby", c => VrConfig.Section(c, "power", true)["turnOffScreensTimeout"] = 600.0));
            var mid = await Task.Run(Live);
            await Task.Run(() => VrConfig.Update("test-standby-zurueck", c => VrConfig.Section(c, "power", true)["turnOffScreensTimeout"] = before));
            var after = await Task.Run(Live);
            AppLog.Info($"STB-TEST vorher={before} s -> gesetzt: {mid} -> zurueck: {after}");
            Close();
        };
        int lt = Array.IndexOf(args, "--logtest");
        if (lt >= 0 && lt + 1 < args.Length) Loaded += async (_, _) =>
        {
            var r = ControllerCheck.AnalyzeLog(args[lt + 1]);
            AppLog.Info($"LOG-TEST sync(neu={r.SyncRestarts} stabil={r.SyncStable}) lost={r.DriverLost} jump={r.DriverJumps} bt={r.DriverDisconnects} spruenge={r.JumpsTotal} nachSync={r.JumpsAfterSync}");
            foreach (var e in r.Events.Where(e => e.Kind.StartsWith("Positionssprung"))) AppLog.Info($"LOG-EV {e.TimeText} {e.Device} {e.Kind} {e.Detail}");
            await Task.Delay(300);
            Close();
        };
        int tk = Array.IndexOf(args, "--tktest");
        if (tk >= 0 && tk + 1 < args.Length) Loaded += async (_, _) =>
        {
            // Waechter in einem Testordner pruefen: Fall-Name aus der Datei "fall.txt"
            ToolkitGuard.BinOverride = args[tk + 1];
            var st = ToolkitGuard.Check();
            AppLog.Info($"TK-TEST {System.IO.File.ReadAllText(System.IO.Path.Combine(args[tk + 1], "fall.txt")).Trim()} -> {st.State} (wieder einsetzbar: {st.CanReinstall})");
            await Task.Delay(300);
            Close();
        };
        int cv = Array.IndexOf(args, "--camviz");
        if (cv >= 0 && cv + 1 < args.Length) Loaded += async (_, _) =>
        {
            // Bereichsansicht mit nachgestellter Situation zeichnen + Richtungshinweise pruefen
            var dir = args[cv + 1]; System.IO.Directory.CreateDirectory(dir);
            void Render(string file, CameraZoneTest.Progress pr)
            {
                var map = new ZoneMap { Width = 900, Height = 300 }; map.Show(pr);
                var host = new Border { Background = Background, Child = map, Padding = new Thickness(10) };
                host.Measure(new Size(920, 320)); host.Arrange(new Rect(0, 0, 920, 320)); host.UpdateLayout();
                var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(920, 320, 96, 96, System.Windows.Media.PixelFormats.Pbgra32); bmp.Render(host);
                var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
                using var fs = System.IO.File.Create(System.IO.Path.Combine(dir, file)); enc.Save(fs);
            }
            var dots = new List<CameraZoneTest.CtlDot> { new("Linker Controller", -30, -20, "Unten links", true), new("Rechter Controller", 25, 12, "Oben rechts", true) };
            Render("falsch.png", new(1, 5, "Oben links", "", 3.4, 8, false, "Linker Controller ist in „Unten links“ – weiter nach oben", true, dots, new() { "Mitte" }, new(), false));
            var dots2 = new List<CameraZoneTest.CtlDot> { new("Linker Controller", -32, 18, "Oben links", true) };
            Render("richtig.png", new(1, 5, "Oben links", "", 5.8, 8, true, "✓ Linker Controller ist richtig – ruhig halten", true, dots2, new() { "Mitte" }, new(), false));
            var h = new[] { CameraZoneTest.HintTo("Oben links", -30, -20, "Unten links"), CameraZoneTest.HintTo("Oben links", 25, 12, "Oben rechts"), CameraZoneTest.HintTo("Unten rechts", 2, 3, "Mitte"), CameraZoneTest.HintTo("Mitte", -30, 5, "Oben links"), CameraZoneTest.HintTo("Oben rechts", 0, 0, null) };
            AppLog.Info("CAMVIZ-HINWEISE " + string.Join(" | ", h));
            await Task.Delay(300); Close();
        };
        if (args.Contains("--judgetest")) Loaded += async (_, _) =>
        {
            // Einordnung links/rechts mit nachgestellten Faellen pruefen
            CtlStats C(string n, double conPct, double trPct, int bt, float bat) => new CtlStats { Name = n, EverConnected = true, Samples = 10000, ConnectedSamples = (long)(conPct * 100), TrackedSamples = (long)(trPct * 100), BtDropouts = bt, LongestBtMs = bt > 0 ? 180 : 0, Battery = bat };
            var cases = new (string name, CtlStats l, CtlStats r)[]
            {
                ("1 beide gut", C("Links", 100, 99.5, 0, .8f), C("Rechts", 100, 99.2, 0, .7f)),
                ("2 nur links Funk, Akku voll", C("Links", 98, 97, 3, .9f), C("Rechts", 100, 99, 0, .8f)),
                ("3 beide Funk", C("Links", 98, 97, 2, .9f), C("Rechts", 97, 96, 4, .8f)),
                ("4 rechts Tracking schlecht", C("Links", 100, 99, 0, .9f), C("Rechts", 100, 85, 0, .8f)),
                ("5 beide Tracking schlecht", C("Links", 100, 84, 0, .9f), C("Rechts", 100, 86, 0, .8f)),
                ("6 links Funk, Akku leer", C("Links", 97, 96, 2, .1f), C("Rechts", 100, 99, 0, .8f)),
            };
            foreach (var (name, l, r) in cases)
            {
                var res = new ControllerResult { Seconds = 40, Controllers = new() { l, r } };
                AppLog.Info("JUDGE " + name + " => " + string.Join(" || ", AllInOnePage.JudgeControllers(res).Select(f => f.Cat + ": " + f.Text)));
            }
            await Task.Delay(300); Close();
        };
        if (args.Contains("--ovstress")) Loaded += async (_, _) =>
        {
            // Belastungstest: 10 s ohne Tafel, 10 s mit staendig wechselnder Tafel – verworfene/umprojizierte Bilder des Compositors vergleichen
            (uint drop, uint repro, uint pres) Stats() { if (!VrLink.Acquire(out _)) return (0, 0, 0); try { var s = FramePacer.OpenVR.GetCumulativeStats(); return (s.NumDroppedFrames, s.NumReprojectedFrames, s.NumFramePresents); } finally { VrLink.Release(); } }
            // Compositor-Bildzeiten: Luecken zwischen aufeinanderfolgenden Bildern (Haenger = grosse Luecke)
            async Task<string> Frames(int ms, Func<Task> during)
            {
                var gaps = new List<double>(); uint lastIdx = 0; double lastT = 0; int miss = 0; var sw2 = System.Diagnostics.Stopwatch.StartNew();
                var task = during?.Invoke();
                while (sw2.ElapsedMilliseconds < ms)
                {
                    if (VrLink.Acquire(out _)) try { foreach (var f in FramePacer.OpenVR.GetFrameTimings(64)) { if (f.FrameIndex <= lastIdx) continue; if (lastT > 0) gaps.Add((f.SystemTimeInSeconds - lastT) * 1000); if (f.NumDroppedFrames > 0 || f.NumMisPresented > 0) miss++; lastT = f.SystemTimeInSeconds; lastIdx = f.FrameIndex; } } finally { VrLink.Release(); }
                    await Task.Delay(200);
                }
                if (task != null) await task;
                gaps.Sort();
                return gaps.Count == 0 ? "keine Daten" : $"{gaps.Count} Bilder, Median {gaps[gaps.Count / 2]:F1} ms, 99 % {gaps[(int)(gaps.Count * 0.99)]:F1} ms, längste Lücke {gaps[^1]:F1} ms, fehlerhaft {miss}";
            }
            var ohne = await Frames(8000, null);
            var ov2 = new HeadsetOverlay(); int calls2 = 0;
            var mit = await Frames(8000, async () => { var s3 = System.Diagnostics.Stopwatch.StartNew(); while (s3.ElapsedMilliseconds < 7800) { ov2.Show("Belastungstest", "Zähler " + calls2, $"{s3.ElapsedMilliseconds / 1000.0:F1} s", Level.Ok); calls2++; await Task.Delay(50); } });
            ov2.Dispose();
            AppLog.Info($"OV-FRAMES ohne Tafel: {ohne} | mit Tafel: {mit} | übertragen {ov2.Pushes}");
            var a0 = Stats(); await Task.Delay(10000); var a1 = Stats();
            var ov = new HeadsetOverlay(); var sw = System.Diagnostics.Stopwatch.StartNew(); int calls = 0;
            var b0 = Stats();
            while (sw.ElapsedMilliseconds < 10000) { ov.Show("Belastungstest", "Zähler " + calls, $"{sw.ElapsedMilliseconds / 100.0:F1} s", Level.Ok); calls++; await Task.Delay(50); }
            var b1 = Stats();
            ov.Dispose();
            AppLog.Info($"OV-STRESS ohne Tafel: {a1.pres - a0.pres} Bilder, {a1.drop - a0.drop} verworfen, {a1.repro - a0.repro} umprojiziert | mit Tafel: {b1.pres - b0.pres} Bilder, {b1.drop - b0.drop} verworfen, {b1.repro - b0.repro} umprojiziert | Aufrufe {calls}, übertragen {ov.Pushes}, Fehler {ov.LastError ?? "keiner"}");
            Close();
        };
        if (args.Contains("--ovtest")) Loaded += async (_, _) =>
        {
            // Einblendung in der Brille testen (8 s), Fehler protokollieren
            var ov = new HeadsetOverlay();
            ov.Show("Test: Einblendung in der Brille", "Wenn du das liest, funktioniert die Anzeige im Headset.", "✓ PSVR2 Master Toolkit", Level.Ok);
            AppLog.Info("OV-TEST gezeigt: Fehler=" + (ov.LastError ?? "keiner"));
            await Task.Delay(8000);
            ov.Hide(); ov.Dispose();
            AppLog.Info("OV-TEST ausgeblendet: Fehler=" + (ov.LastError ?? "keiner"));
            Close();
        };
        if (args.Contains("--zonetest")) Loaded += async (_, _) =>
        {
            // Bereichszuordnung mit bekannten Lagen pruefen (Brille am Ursprung; geradeaus bzw. 90 Grad nach links gedreht)
            var gerade = new FramePacer.DevicePose { M00 = 1, M11 = 1, M22 = 1 };
            var links90 = new FramePacer.DevicePose { M02 = 1, M11 = 1, M20 = -1 };   // Blick entlang -X
            string Z(FramePacer.DevicePose h, float x, float y, float z) => CameraZoneTest.ZoneOf(h, x, y, z, out _, out _) ?? "hinten";
            var r = new[]
            {
                $"gerade vorn={Z(gerade, 0, 0, -1)}", $"gerade obenlinks={Z(gerade, -0.5f, 0.5f, -1)}", $"gerade untenrechts={Z(gerade, 0.5f, -0.5f, -1)}",
                $"gerade hinten={Z(gerade, 0, 0, 1)}", $"gedreht vorn={Z(links90, -1, 0, 0)}", $"gedreht obenlinks={Z(links90, -1, 0.5f, 0.5f)}", $"gedreht untenrechts={Z(links90, -1, -0.5f, -0.5f)}",
            };
            AppLog.Info("ZONE-TEST " + string.Join(" | ", r));
            await Task.Delay(300); Close();
        };
        if (args.Contains("--traytest")) Loaded += async (_, _) =>
        {
            // Infobereich-Test: ausblenden, Zustand pruefen, zurueckholen, Zustand pruefen
            await Task.Delay(500);
            ToTray();
            await Task.Delay(1500);
            bool hidden = !IsVisible, trayOn = _tray?.Visible == true, iconOk = _tray?.Icon != null;
            FromTray();
            await Task.Delay(500);
            AppLog.Info($"TRAY-TEST versteckt={hidden} symbol={trayOn} icon={iconOk} text='{_tray?.Text}' -> zurueck sichtbar={IsVisible} symbolAus={_tray?.Visible == false}");
            Close();
        };
        if (args.Contains("--vrtest")) Loaded += async (_, _) =>
        {
            // Nur Verbindungstest (liest, aendert nichts): Verbinden, Szene-PID lesen, trennen
            var r = await Task.Run(() =>
            {
                if (!VrLink.Acquire(out var err)) return "FEHLER " + err;
                try { return $"OK Szene-PID {FramePacer.OpenVR.SceneProcessId()}"; } finally { VrLink.Release(); }
            });
            AppLog.Info("VR-Test: " + r);
            await Task.Delay(500);
            Close();
        };
    }

    void Nav_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (Nav.SelectedItem is not NavEntry n) return;
        PageTitle.Text = n.Title; PageSub.Text = n.Page.Subtitle;
        PageHost.Content = n.Page;
        n.Page.OnShown();
    }

    public void Go<T>() where T : PageBase
    {
        var e = _nav.FirstOrDefault(n => n.Page is T);
        if (e != null) Show(e);
    }

    // Umschalter „Standard / Erweitert“: blendet nur Reiter aus, alle Einstellungen wirken weiter
    bool _advanced;
    System.Windows.Data.ListCollectionView _view;

    public static bool NavVisible(string group, bool advanced) => advanced || group is not ("Erweiterte Einstellungen" or "Experimentell");

    /// <summary>Reiter anzeigen; liegt er im ausgeblendeten Bereich, wird auf „Erweitert“ umgeschaltet.</summary>
    void Show(NavEntry e)
    {
        if (!NavVisible(e.Group, _advanced)) SetAdvanced(true, true);
        Nav.SelectedItem = e;
    }

    void SetAdvanced(bool on, bool save)
    {
        var current = Nav.SelectedItem as NavEntry;
        _advanced = on;
        _view.Refresh();
        if (current != null) Nav.SelectedItem = NavVisible(current.Group, on) ? current : _nav[0];
        var seg = Ui.Segments("modus", new (string, object)[] { ("Standard", false), ("Erweitert", true) }, on, v => SetAdvanced((bool)v, true));
        seg.HorizontalAlignment = HorizontalAlignment.Center;
        ModeRow.Content = seg;
        if (save) { AppSettings.Current.ShowAdvanced = on; AppSettings.Current.Save(); }
    }

    public T Page<T>() where T : PageBase => (T)_nav.First(n => n.Page is T).Page;

    public void RefreshStatus() => UpdateVrState();

    // ------------------------------------------------------------------ Geraete-Symbole
    readonly DeviceBadge _hmd = new("Brille", false), _left = new("Links", true), _right = new("Rechts", true);
    DeviceSnapshot _dev;
    bool _closing;

    async Task DeviceLoop()
    {
        while (!_closing)
        {
            try { ShowDevices(await Task.Run(DeviceMonitor.Poll)); } catch (Exception ex) { AppLog.Warn("Gerätestatus: " + ex.Message); }
            await Task.Delay(2000);
        }
    }

    void ShowDevices(DeviceSnapshot s)
    {
        _dev = s;
        HeadDot.Update(s);
        _hmd.Update(s.Hmd); _left.Update(s.Left); _right.Update(s.Right);
        UpdateTrayText();
    }

    // ------------------------------------------------------------------ Infobereich (Tray)
    System.Windows.Forms.NotifyIcon _tray;
    bool _trayHintShown;
    public bool InTray => _tray != null && _tray.Visible && !IsVisible;

    void TrayBtn_Click(object sender, RoutedEventArgs e) => ToTray();

    async void VrFixBtn_Click(object sender, RoutedEventArgs e)
    {
        await Ui.Guard(async () =>
        {
            VrFixBtn.Content = "Startet neu …";
            await Task.Run(DeviceMonitor.Release);
            await SteamVr.Restart();
        }, VrFixBtn);
        VrFixBtn.Content = "SteamVR neu starten";
        UpdateVrState();
    }
    void MinBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void MaxBtn_Click(object sender, RoutedEventArgs e) => WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
    void CloseBtn_Click(object sender, RoutedEventArgs e) => Close();

    void Window_StateChanged(object sender, EventArgs e)
    {
        bool max = WindowState == WindowState.Maximized;
        MaxBtn.Content = max ? "" : "";
        MaxBtn.ToolTip = max ? "Wiederherstellen" : "Maximieren";
        // Maximiert ragt ein Fenster mit eigener Titelleiste um den Rahmen ueber den Bildschirm hinaus
        RootBorder.Padding = max ? new Thickness(7) : new Thickness(0);
    }

    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        // Windows 11: abgerundete Ecken auch mit eigener Titelleiste (auf Windows 10 ohne Wirkung)
        var hwnd = new System.Windows.Interop.WindowInteropHelper(this).Handle;
        int round = 2; try { DwmSetWindowAttribute(hwnd, 33, ref round, sizeof(int)); } catch { }
        // Systemweite Tastenkuerzel (nicht in Testlaeufen mit "--"-Schaltern)
        if (!Environment.GetCommandLineArgs().Skip(1).Any(a => a.StartsWith("--"))) { DefineHotkeys(); Hotkeys.Register(hwnd); }
    }

    /// <summary>Alle Tastenkürzel: Strg + Alt + Taste. Jede Aktion läuft im Hintergrund und wird angesagt.</summary>
    internal void DefineHotkeys()
    {
        if (Hotkeys.All.Count > 0) return;
        static void Bg(Func<bool> f, string ok, string fail) => Task.Run(() =>
        {
            bool r = false; try { r = f(); } catch { }
            Speech.Say(r ? ok : fail + (Recenter.LastError != null ? ". " + Recenter.LastError : ""), true);
        });
        static void Bgv(Action a) => Task.Run(() => { try { a(); } catch (Exception ex) { AppLog.Warn(ex.Message); Speech.Say("Nicht möglich.", true); } });
        const uint Z = 0x5A, Up = 0x26, Down = 0x28, Left = 0x25, Right = 0x27;
        Hotkeys.Define(false, Z, "Strg+Alt+Z", "Zentrieren (Position und Blickrichtung)", () => Bg(Recenter.CenterHere, "Zentriert", "Zentrieren nicht möglich"));
        Hotkeys.Define(false, Up, "Strg+Alt+↑", "Im Spiel 1 cm größer", () => Bg(() => Recenter.Height(1), "Ein Zentimeter größer", "Nicht möglich"));
        Hotkeys.Define(false, Down, "Strg+Alt+↓", "Im Spiel 1 cm kleiner", () => Bg(() => Recenter.Height(-1), "Ein Zentimeter kleiner", "Nicht möglich"));
        Hotkeys.Define(true, Up, "Strg+Alt+Umschalt+↑", "Im Spiel 5 cm größer", () => Bg(() => Recenter.Height(5), "Fünf Zentimeter größer", "Nicht möglich"));
        Hotkeys.Define(true, Down, "Strg+Alt+Umschalt+↓", "Im Spiel 5 cm kleiner", () => Bg(() => Recenter.Height(-5), "Fünf Zentimeter kleiner", "Nicht möglich"));
        Hotkeys.Define(false, Left, "Strg+Alt+←", "15° nach links drehen", () => Bg(() => Recenter.Turn(15), "Links gedreht", "Nicht möglich"));
        Hotkeys.Define(false, Right, "Strg+Alt+→", "15° nach rechts drehen", () => Bg(() => Recenter.Turn(-15), "Rechts gedreht", "Nicht möglich"));
        Hotkeys.Define(true, Left, "Strg+Alt+Umschalt+←", "45° nach links drehen", () => Bg(() => Recenter.Turn(45), "Fünfundvierzig Grad links", "Nicht möglich"));
        Hotkeys.Define(true, Right, "Strg+Alt+Umschalt+→", "45° nach rechts drehen", () => Bg(() => Recenter.Turn(-45), "Fünfundvierzig Grad rechts", "Nicht möglich"));
        Hotkeys.Define(false, 0x55, "Strg+Alt+U", "Ausrichtung rückgängig", () => Bg(Recenter.UndoLast, "Rückgängig gemacht", "Nichts rückgängig zu machen"));
        Hotkeys.Define(false, 0x52, "Strg+Alt+R", "Raumkalibrierung starten (Sony)", () => Dispatcher.BeginInvoke(() => { if (SetupPage.Start(SetupPage.PlayAreaExe, false)) Speech.Say("Raumkalibrierung startet", true); }));
        Hotkeys.Define(false, 0x47, "Strg+Alt+G", "Blick-Kalibrierung starten (Toolkit)", () => Dispatcher.BeginInvoke(() => { if (SetupPage.Start(SetupPage.UnitySetupExe, false)) Speech.Say("Blick-Kalibrierung startet", true); }));
        Hotkeys.Define(false, 0x46, "Strg+Alt+F", "Zitterfilter umschalten (aus → leicht → mittel → stark → sehr stark)", () => Bgv(TuningPage.CycleSmoothing));
        Hotkeys.Define(false, 0x4B, "Strg+Alt+K", "Fingerbewegung an/aus", () => Bgv(TuningPage.ToggleFingers));
        Hotkeys.Define(false, 0x56, "Strg+Alt+V", "Vibration der Brille an/aus", () => Bgv(SteamVrPage.ToggleRumble));
        Hotkeys.Define(false, 0x48, "Strg+Alt+H", "Headset-Test öffnen", () => Dispatcher.BeginInvoke(() => { FromTray(); Activate(); Go<HeadsetTestPage>(); }));
        Hotkeys.Define(false, 0x54, "Strg+Alt+T", "Gesamttest öffnen", () => Dispatcher.BeginInvoke(() => { FromTray(); Activate(); Go<AllInOnePage>(); }));
        Hotkeys.Define(false, 0x4D, "Strg+Alt+M", "Messung & Optimal öffnen", () => Dispatcher.BeginInvoke(() => { FromTray(); Activate(); Go<MeasurePage>(); }));
        Hotkeys.Define(false, 0x45, "Strg+Alt+E", "Einrichtung öffnen", () => Dispatcher.BeginInvoke(() => { FromTray(); Activate(); Go<SetupPage>(); }));
    }

    System.Windows.Forms.NotifyIcon Tray()
    {
        if (_tray != null) return _tray;
        var icon = System.Drawing.Icon.ExtractAssociatedIcon(Environment.ProcessPath) ?? System.Drawing.SystemIcons.Application;
        _tray = new System.Windows.Forms.NotifyIcon { Icon = icon, Text = "PSVR2 Master Toolkit", Visible = false };
        var menu = new System.Windows.Forms.ContextMenuStrip();
        menu.Items.Add("Öffnen", null, (_, _) => FromTray());
        menu.Items.Add("Messung && Optimal", null, (_, _) => { FromTray(); Go<MeasurePage>(); });
        menu.Items.Add("Controller-Test", null, (_, _) => { FromTray(); Go<ControllerPage>(); });
        menu.Items.Add(new System.Windows.Forms.ToolStripSeparator());
        menu.Items.Add("Beenden", null, (_, _) => { FromTray(); Close(); });
        _tray.ContextMenuStrip = menu;
        _tray.MouseClick += (_, a) => { if (a.Button == System.Windows.Forms.MouseButtons.Left) FromTray(); };
        return _tray;
    }

    /// <summary>Fenster ausblenden, App laeuft im Infobereich weiter (Messungen und Tests laufen mit).</summary>
    public void ToTray()
    {
        var t = Tray();
        UpdateTrayText();
        t.Visible = true;
        Hide();
        if (!_trayHintShown)
        {
            t.ShowBalloonTip(3000, "PSVR2 Master Toolkit", "Läuft im Infobereich weiter. Klick auf das Symbol öffnet das Fenster wieder.", System.Windows.Forms.ToolTipIcon.Info);
            _trayHintShown = true;
        }
        AppLog.Info("In den Infobereich minimiert.");
    }

    public void FromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        if (_tray != null) _tray.Visible = false;
    }

    void UpdateTrayText()
    {
        if (_tray == null) return;
        bool run = SteamVr.Running, broken = run && SteamVr.NamespaceBroken;
        var s = "PSVR2 Master Toolkit – " + (broken ? "SteamVR hängt" : run ? "SteamVR läuft" : "SteamVR beendet");
        string Bat(DeviceInfo d, string k) => d != null && d.HasBattery && d.State != DevState.Off ? $" · {k} {Math.Round(d.Battery * 100)} %" : "";
        if (_dev != null) s += Bat(_dev.Left, "L") + Bat(_dev.Right, "R");
        _tray.Text = s.Length > 63 ? s[..63] : s;   // Windows-Grenze fuer Symbol-Tooltips
    }

    protected override void OnClosed(EventArgs e)
    {
        _closing = true;
        _timer.Stop();
        Hotkeys.Unregister();
        AppLog.Added -= _logHandler;
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); _tray = null; }
        base.OnClosed(e);
    }

    /// <summary>Selbsttest: jede Seite aufrufen, als PNG speichern, Fehler in selftest.txt. Aufruf: PSVR2-Master-Toolkit.exe --selftest Ordner</summary>
    public async Task SelfTest(string dir)
    {
        SetAdvanced(true, false);   // alle Seiten pruefen, ohne die gemerkte Wahl zu aendern
        System.IO.Directory.CreateDirectory(dir);
        var report = new List<string>();
        for (int i = 0; i < _nav.Count; i++)
        {
            Show(_nav[i]);
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            await Task.Delay(400);
            _nav[i].Page.Refresh();   // zweiter Aufbau wie nach einer Aktion (findet Eltern-Konflikte)
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            UpdateLayout();
            var errors = FindTexts(_nav[i].Page).Where(t => t.StartsWith("Seite konnte nicht geladen werden")).ToList();
            report.Add($"{_nav[i].Title}: {(errors.Count == 0 ? "OK" : string.Join(" | ", errors))}");
            var dpi = System.Windows.Media.VisualTreeHelper.GetDpi(this);
            var content = (FrameworkElement)Content;
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap((int)(content.ActualWidth * dpi.DpiScaleX), (int)(content.ActualHeight * dpi.DpiScaleY), dpi.PixelsPerInchX, dpi.PixelsPerInchY, System.Windows.Media.PixelFormats.Pbgra32);
            var dv = new System.Windows.Media.DrawingVisual();
            using (var dc = dv.RenderOpen()) { dc.DrawRectangle(Background, null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); dc.DrawRectangle(new System.Windows.Media.VisualBrush(content), null, new Rect(0, 0, content.ActualWidth, content.ActualHeight)); }
            bmp.Render(dv);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder(); enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using (var fs = System.IO.File.Create(System.IO.Path.Combine(dir, $"{i}_{_nav[i].Page.GetType().Name}.png"))) enc.Save(fs);
        }
        report.AddRange(AppLog.Entries.Where(e => e.Level == Level.Bad).Select(e => "LOG-FEHLER: " + e.Text));
        System.IO.File.WriteAllLines(System.IO.Path.Combine(dir, "selftest.txt"), report);
        Close();
    }

    static IEnumerable<string> FindTexts(DependencyObject o)
    {
        if (o is TextBlock tb && tb.Text != null) yield return tb.Text;
        int n = System.Windows.Media.VisualTreeHelper.GetChildrenCount(o);
        for (int i = 0; i < n; i++) foreach (var t in FindTexts(System.Windows.Media.VisualTreeHelper.GetChild(o, i))) yield return t;
    }

    TkState? _lastTk;
    Action<LogEntry> _logHandler;

    /// <summary>Toolkit-Waechter: meldet einen Wechsel (z. B. Steam hat den Treiber ersetzt) einmalig im Protokoll und per Infobereich.</summary>
    void CheckToolkit()
    {
        var st = ToolkitGuard.Check();
        if (_lastTk == st.State) return;
        bool first = _lastTk == null;
        _lastTk = st.State;
        if (st.Level is Level.Bad or Level.Warn)
        {
            AppLog.Add(st.Level, "PSVR2 Toolkit: " + st.Text);
            if (!first && _tray != null && _tray.Visible)
                _tray.ShowBalloonTip(6000, "PSVR2 Master Toolkit", st.Text, System.Windows.Forms.ToolTipIcon.Warning);
        }
        else if (!first) AppLog.Ok("PSVR2 Toolkit: " + st.Text);
    }

    void UpdateVrState()
    {
        if (_closing) return;
        if (AppSettings.Current.ToolkitGuardAuto) CheckToolkit();
        if (AppSettings.Current.MrAutoAllow && SteamVr.Running) _ = Task.Run(() => { try { MixedReality.AutoAllow(); } catch { } });
        if (SteamVr.Running && MixedReality.Registered && !MixedReality.HasCalibration) _ = Task.Run(() => { try { MixedReality.UpdateCalibration(); } catch { } });
        bool run = SteamVr.Running, broken = run && SteamVr.NamespaceBroken;
        VrDot.Fill = Ui.B(broken ? "Bad" : run ? "Ok" : "Muted");
        VrState.Text = broken ? "SteamVR hängt" : run ? "SteamVR läuft" : "SteamVR beendet";
        VrDetail.Text = broken ? "Verbindungsdienst ausgefallen" : run ? "Änderungen wirken live" : "Änderungen gehen in die Datei";
        VrFixBtn.Visibility = broken ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrayText();
    }
}
