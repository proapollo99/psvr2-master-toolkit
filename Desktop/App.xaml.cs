using System.Windows;
using System.Windows.Threading;
using FramePacer.Core;

namespace FramePacer.App;

public partial class App : Application
{
    // Nur eine Instanz: ein zweiter Start holt das laufende Fenster nach vorn (auch aus dem Infobereich) und beendet sich.
    const string MutexName = @"Local\PSVR2-Tools-Einzelinstanz", ShowName = @"Local\PSVR2-Tools-Anzeigen";
    static Mutex _single;
    static EventWaitHandle _show;

    protected override void OnStartup(StartupEventArgs e)
    {
        bool testMode = e.Args.Any(a => a.StartsWith("--"));   // interne Selbsttests duerfen parallel laufen
        if (!testMode)
        {
            _single = new Mutex(true, MutexName, out bool first);
            if (!first)
            {
                try { EventWaitHandle.OpenExisting(ShowName).Set(); } catch { }
                Environment.Exit(0);
                return;
            }
            _show = new EventWaitHandle(false, EventResetMode.AutoReset, ShowName);
            new Thread(() =>
            {
                while (_show.WaitOne())
                    Dispatcher.BeginInvoke(() =>
                    {
                        if (MainWindow is MainWindow w) { w.FromTray(); w.Topmost = true; w.Topmost = false; w.Activate(); }
                    });
            }) { IsBackground = true, Name = "Einzelinstanz" }.Start();
        }

        // Umbenennung: alte Protokoll-/Einstellungsdatei (FramePacer.log, PSVR2-Tools.json) uebernehmen, bevor etwas geschrieben wird
        int migriert = Paths.MigrateOldNames();
        if (migriert > 0) AppLog.Info($"{migriert} Datei(en) auf den neuen Namen PSVR2 Master Toolkit umgestellt.");

        // Unerwartete Fehler nie still schlucken: ins Protokoll und als Meldung zeigen, App bleibt offen
        DispatcherUnhandledException += (_, a) =>
        {
            AppLog.Bad("Unerwarteter Fehler: " + a.Exception);
            MessageBox.Show(a.Exception.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Error);
            a.Handled = true;
        };
        AppDomain.CurrentDomain.UnhandledException += (_, a) =>
        {
            // Harter Absturz: wenigstens ins Protokoll schreiben, damit er nachvollziehbar ist
            try { System.IO.File.AppendAllText(Paths.LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [Bad] ABSTURZ: {a.ExceptionObject}{Environment.NewLine}"); } catch { }
        };
        TaskScheduler.UnobservedTaskException += (_, a) => { AppLog.Bad("Hintergrundfehler: " + a.Exception.InnerException?.Message); a.SetObserved(); };
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        // Erst die Statusabfrage sauber loesen, dann trennen (kein Zugriff auf getrennte Schnittstelle)
        try { FramePacer.App.Pages.SteamVrPage.StopRumble(); } catch { }   // Brillen-Vibration nie anlassen
        try { if (PoseLog.On) PoseLog.Enable(false); } catch { }   // App waehrend des Controller-Tests geschlossen
        try { DeviceMonitor.Release(); } catch { }
        try { VrLink.Shutdown(); } catch { }
        base.OnExit(e);
    }
}
