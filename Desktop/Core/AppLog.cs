using System.Collections.ObjectModel;
using System.IO;
using System.Windows;

namespace FramePacer.Core;

public enum Level { Info, Ok, Warn, Bad }

public sealed record LogEntry(DateTime Time, Level Level, string Text)
{
    public string TimeText => Time.ToString("HH:mm:ss");
}

/// <summary>Zentrales Protokoll: Seite "Protokoll", Statusleiste und Datei PSVR2-Master-Toolkit.log.</summary>
public static class AppLog
{
    public static ObservableCollection<LogEntry> Entries { get; } = new();
    public static event Action<LogEntry> Added;
    static readonly object Gate = new();

    public static void Info(string t) => Add(Level.Info, t);
    public static void Ok(string t) => Add(Level.Ok, t);
    public static void Warn(string t) => Add(Level.Warn, t);
    public static void Bad(string t) => Add(Level.Bad, t);

    public static void Add(Level l, string t)
    {
        var e = new LogEntry(DateTime.Now, l, t);
        try { lock (Gate) File.AppendAllText(Paths.LogFile, $"{e.Time:yyyy-MM-dd HH:mm:ss} [{l}] {t}{Environment.NewLine}"); } catch { }
        var app = Application.Current;
        if (app == null) return;
        app.Dispatcher.BeginInvoke(() =>
        {
            Entries.Add(e);
            while (Entries.Count > 2000) Entries.RemoveAt(0);
            Added?.Invoke(e);
        });
    }
}

/// <summary>Ordner: Wurzel der PSVR2-Master-Toolkit-Installation (dort liegen Backups, Messungen, FoveatedModul).</summary>
public static class Paths
{
    static readonly string _root = FindRoot();
    /// <summary>Nur fuer automatische Tests: anderer Wurzelordner (Backups, Protokoll) statt der echten Installation.</summary>
    public static string RootOverride { get; set; }
    public static string Root => RootOverride ?? _root;
    public static string Backups => Path.Combine(Root, "Backups");
    public static string Messungen => Path.Combine(Root, "Messungen");
    public static string ModulBin => Path.Combine(Root, "FoveatedModul", "bin");
    public static string LogFile => Path.Combine(Root, "PSVR2-Master-Toolkit.log");
    public static string SettingsFile => Path.Combine(Root, "PSVR2-Master-Toolkit.json");

    /// <summary>Alte Dateinamen (vor der Umbenennung) auf die neuen umstellen. Nichts wird geloescht oder ueberschrieben:
    /// existiert die neue Datei schon, bleibt die alte unangetastet liegen. Gibt die Anzahl umbenannter Dateien zurueck.</summary>
    public static int MigrateOldNames()
    {
        int n = 0;
        foreach (var (alt, neu) in new[] { ("FramePacer.log", LogFile), ("PSVR2-Tools.json", SettingsFile) })
        {
            try
            {
                var a = Path.Combine(Root, alt);
                if (File.Exists(a) && !File.Exists(neu)) { File.Move(a, neu); n++; }
            }
            catch { }   // gesperrt/keine Rechte: alte Datei bleibt, neue wird frisch angelegt
        }
        return n;
    }

    static string FindRoot()
    {
        var d = new DirectoryInfo(AppContext.BaseDirectory);
        for (var cur = d; cur != null; cur = cur.Parent)
            if (File.Exists(Path.Combine(cur.FullName, "PSVR2-Master-Toolkit.root")) || File.Exists(Path.Combine(cur.FullName, "PSVR2-Tools.root")) || Directory.Exists(Path.Combine(cur.FullName, "FoveatedModul")) || File.Exists(Path.Combine(cur.FullName, "PSVR2-FramePacer.ps1")))
                return cur.FullName;
        return d.FullName;
    }
}
