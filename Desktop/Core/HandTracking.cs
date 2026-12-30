using System.Diagnostics;
using System.IO;
using System.Text.Json;

namespace FramePacer.Core;

/// <summary>Bedient das Handtracking im Installationsordner (kommt mit dem Installationspaket).</summary>
public static class HandTracking
{
    public static string Dir => Path.Combine(Paths.Root, "HandTracking");

    static string Python(string dir) => Path.Combine(dir, ".venv", "Scripts", "python.exe");

    public static bool IsInstalled(string dir) =>
        !string.IsNullOrWhiteSpace(dir) && File.Exists(Path.Combine(dir, "handtracking.ps1")) && File.Exists(Path.Combine(dir, "modus.py")) && File.Exists(Python(dir));

    public static string VrPathsFile => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "openvr", "openvrpaths.vrpath");

    /// <summary>Was fehlt? null = alles da. Repairable: die App kann es selbst richten (Python-Umgebung, Treiber-Anmeldung).</summary>
    public static (string Text, bool Repairable)? Problem(string dir, string vrPathsFile)
    {
        var needed = new[] { "handtracking.ps1", "modus.py", "dienst.py", @"python\python.exe", "site-packages",
            @"modelle\palm_detection_mediapipe_2023feb.onnx", @"modelle\handpose_estimation_psvr2.onnx", @"treiber\psvr2hands\bin\win64\driver_psvr2hands.dll" };
        if (needed.Any(f => !Path.Exists(Path.Combine(dir, f))))
            return ("Das Handtracking ist nicht (vollständig) installiert. Bitte das Installationspaket mit Handtracking ausführen.", false);
        if (!VenvOk(dir)) return ("Die Python-Umgebung fehlt oder ist kaputt.", true);
        if (!DriverRegistered(dir, vrPathsFile)) return ("Der SteamVR-Treiber des Handtrackings ist nicht angemeldet.", true);
        return null;
    }

    static bool VenvOk(string dir)
    {
        try
        {
            return File.Exists(Python(dir)) && File.Exists(Path.Combine(dir, ".venv", "Lib", "site-packages", "handtracking.pth"))
                && File.ReadLines(Path.Combine(dir, ".venv", "pyvenv.cfg")).Any(l => l.StartsWith("home") && l.EndsWith(Path.Combine(dir, "python"), StringComparison.OrdinalIgnoreCase));
        }
        catch (IOException) { return false; }
    }

    static bool DriverRegistered(string dir, string vrPathsFile)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(vrPathsFile));
            var own = Path.Combine(dir, "treiber", "psvr2hands");
            return d.RootElement.GetProperty("external_drivers").EnumerateArray().Any(e => string.Equals(e.GetString(), own, StringComparison.OrdinalIgnoreCase));
        }
        catch { return false; }
    }

    static Task<string> _repair;
    static Action<string> _progress;
    /// <summary>Letzter Schritt der laufenden Reparatur (für die Seite).</summary>
    public static string Step { get; private set; }

    /// <summary>Repariert selbst, was geht (beim App-Start und beim Öffnen der Seite; gleichzeitige Aufrufe teilen sich den Lauf).
    /// -> null, wenn nichts zu tun bleibt, sonst ein Satz, was zu tun ist.</summary>
    public static Task<string> RepairIfNeeded(Action<string> progress)
    {
        _progress += progress;
        return _repair is { IsCompleted: false } ? _repair : _repair = Repair();
    }

    static async Task<string> Repair()
    {
        try
        {
            if (!Directory.Exists(Dir) || Problem(Dir, VrPathsFile) is not { } problem) return null;
            if (!problem.Repairable) return problem.Text;
            var script = Path.Combine(Paths.Root, "HandTracking-Einrichten.ps1");
            if (!File.Exists(script)) return problem.Text + " Bitte das Installationspaket mit Handtracking erneut ausführen.";
            AppLog.Info("Handtracking wird repariert: " + problem.Text);
            var psi = new ProcessStartInfo("powershell.exe") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, RedirectStandardError = true };
            foreach (var a in new[] { "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", script, "-Target", Dir, "-SteamPath", SteamVr.SteamPath, "-Repair" }) psi.ArgumentList.Add(a);
            using var p = Process.Start(psi);
            var error = p.StandardError.ReadToEndAsync();
            while (await p.StandardOutput.ReadLineAsync() is { } line) { Step = line; _progress?.Invoke(line); }
            await p.WaitForExitAsync();
            if (p.ExitCode == 0 && Problem(Dir, VrPathsFile) == null)
            {
                AppLog.Ok("Handtracking repariert. Falls SteamVR läuft: einmal neu starten.");
                return null;
            }
            var why = (await error).Split('\n')[0].Trim();
            AppLog.Warn("Handtracking nicht repariert: " + why);
            return why.Length > 0 ? why : "Bitte das Installationspaket mit Handtracking erneut ausführen.";
        }
        catch (Exception ex) { AppLog.Warn("Handtracking nicht repariert: " + ex.Message); return "Bitte das Installationspaket mit Handtracking erneut ausführen."; }
        finally { Step = null; _progress = null; }
    }

    /// <summary>"voll" (Normal), "sicher" (Safe) oder null, wenn nichts Gültiges gespeichert ist.</summary>
    public static string Finger(string dir)
    {
        try
        {
            using var d = JsonDocument.Parse(File.ReadAllText(Path.Combine(dir, "einstellungen.json")));
            var f = d.RootElement.GetProperty("finger").GetString();
            return f is "voll" or "sicher" ? f : null;
        }
        catch { return null; }
    }

    public static async Task SetFinger(string dir, string finger)
    {
        if (finger is not ("voll" or "sicher")) throw new ArgumentException("Unbekannter Fingermodus: " + finger);
        var (code, text) = await Run(dir, Python(dir), true, "modus.py", "zeigen", "--finger", finger);
        if (code != 0) throw new InvalidOperationException("Umschalten fehlgeschlagen: " + text);
    }

    public static async Task<bool> Running(string dir) => (await Script(dir, "status", true)).code == 0;

    public static async Task Start(string dir)
    {
        // Ohne Umleitung: der Dienst erbt sonst die Ausgabe-Pipe und das Lesen endet erst mit ihm.
        if ((await Script(dir, "start", false)).code != 0)
            throw new InvalidOperationException("Handtracking startet nicht. Läuft SteamVR mit aktivem Treiber psvr2hands? Protokoll im Ordner „aufnahmen“.");
    }

    public static async Task Stop(string dir)
    {
        var (code, text) = await Script(dir, "stop", true);
        if (code != 0) throw new InvalidOperationException("Handtracking ließ sich nicht beenden: " + text);
    }

    static Task<(int code, string text)> Script(string dir, string action, bool capture) =>
        Run(dir, "powershell.exe", capture, "-NoProfile", "-ExecutionPolicy", "Bypass", "-File", Path.Combine(dir, "handtracking.ps1"), action);

    static async Task<(int code, string text)> Run(string dir, string exe, bool capture, params string[] args)
    {
        var psi = new ProcessStartInfo(exe) { WorkingDirectory = dir, UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = capture, RedirectStandardError = capture };
        foreach (var a in args) psi.ArgumentList.Add(a);
        using var p = Process.Start(psi);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(40));   // "stop" wartet selbst bis zu 20 s
        try
        {
            var output = capture ? p.StandardOutput.ReadToEndAsync(limit.Token) : Task.FromResult("");
            var error = capture ? p.StandardError.ReadToEndAsync(limit.Token) : Task.FromResult("");
            await p.WaitForExitAsync(limit.Token);
            return (p.ExitCode, (await output + await error).Trim());
        }
        catch (OperationCanceledException)
        {
            try { p.Kill(); } catch { }
            throw new TimeoutException("Handtracking antwortet nicht.");
        }
    }
}
