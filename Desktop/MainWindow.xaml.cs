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
        if (!args.Any(a => a.StartsWith("--"))) Loaded += (_, _) => _ = HandTracking.RepairIfNeeded(null);
        int st = Array.IndexOf(args, "--selftest");
        if (st >= 0 && st + 1 < args.Length) Loaded += async (_, _) => await SelfTest(args[st + 1]);
        VrLink.Closing += () =>
        {
            foreach (var n in _nav) n.Page.OnSteamVrQuit();
            SteamVrPage.StopRumble();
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
            try
            {
                // SteamVR beendet sich: quittieren und sofort trennen, sonst wird die App hart mitbeendet
                if (VrLink.PollQuit()) { AppLog.Info("SteamVR wird beendet – Verbindung getrennt."); await VrLink.Close(); }
                ShowDevices(await Task.Run(DeviceMonitor.Poll));
            }
            catch (Exception ex) { AppLog.Warn("Gerätestatus: " + ex.Message); }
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

    void TrayBtn_Click(object sender, RoutedEventArgs e) => ToTray();

    async void VrFixBtn_Click(object sender, RoutedEventArgs e)
    {
        await Ui.Guard(async () =>
        {
            VrFixBtn.Content = "Startet neu …";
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
    void DefineHotkeys()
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
    async void CheckToolkit()
    {
        var st = await Task.Run(ToolkitGuard.Check);   // erster Aufruf hasht den Treiber
        if (_closing || _lastTk == st.State) return;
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

    Task _mr = Task.CompletedTask;

    void UpdateVrState()
    {
        if (_closing) return;
        if (AppSettings.Current.ToolkitGuardAuto) CheckToolkit();
        // nie zwei Laeufe gleichzeitig: sie schreiben dieselben Dateien
        if (SteamVr.Running && _mr.IsCompleted) _mr = Task.Run(() =>
        {
            try { if (AppSettings.Current.MrAutoAllow) MixedReality.AutoAllow(); } catch { }
            try { if (MixedReality.Registered && !MixedReality.HasCalibration) MixedReality.UpdateCalibration(); } catch { }
        });
        bool run = SteamVr.Running, broken = run && SteamVr.NamespaceBroken;
        VrDot.Fill = Ui.B(broken ? "Bad" : run ? "Ok" : "Muted");
        VrState.Text = broken ? "SteamVR hängt" : run ? "SteamVR läuft" : "SteamVR beendet";
        VrDetail.Text = broken ? "Verbindungsdienst ausgefallen" : run ? "Änderungen wirken live" : "Änderungen gehen in die Datei";
        VrFixBtn.Visibility = broken ? Visibility.Visible : Visibility.Collapsed;
        UpdateTrayText();
    }
}
