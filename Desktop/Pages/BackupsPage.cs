using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Sicherungen ansehen und zurückspielen (gleiches Format wie die Konsolenversion).</summary>
public sealed class BackupsPage : PageBase
{
    public override string Title => "Sicherungen";
    public override string Subtitle => "Vor jeder Änderung wird automatisch gesichert – hier lässt sich jeder Stand zurückholen";
    public override string Icon => "";

    int _limit = 25;

    protected override void Build()
    {
        var list = Backups.List();
        var head = new StackPanel();
        head.Children.Add(Ui.Status(Level.Info, $"{list.Count} Sicherungen in {Paths.Backups}"));
        head.Children.Add(Ui.Status(Level.Info, $"Automatisch aufgeräumt: von Ausrichtungen bleiben die neuesten {Backups.KeepAusrichtung}, sonst die neuesten {Backups.KeepOther}. Treiber-Sicherungen bleiben immer."));
        head.Children.Add(Ui.Status(Level.Info, "SteamVR-Einstellungen lassen sich nur zurückspielen, während SteamVR beendet ist – es wird dafür kurz beendet."));
        head.Children.Add(Ui.Buttons(
            Ui.Btn("Neue Sicherung", (_, _) => _ = Ui.Guard(async () => { await Task.Run(() => Backups.Create("manuell")); Refresh(); })),
            Ui.Btn("Alte aufräumen", (_, _) => _ = Ui.Guard(async () => { int n = await Task.Run(Backups.Prune); if (n == 0) AppLog.Info("Nichts aufzuräumen."); Refresh(); })),
            Ui.Btn("Ordner öffnen", (_, _) => { Directory.CreateDirectory(Paths.Backups); Process.Start(new ProcessStartInfo(Paths.Backups) { UseShellExecute = true }); })));
        Add(Ui.Card("Übersicht", head));

        var sp = new StackPanel();
        if (list.Count == 0) sp.Children.Add(Ui.Status(Level.Info, "Noch keine Sicherungen."));
        foreach (var b in list.Take(_limit))
        {
            var row = new DockPanel { Margin = new Thickness(0, 0, 0, 6) };
            bool any = b.CanRestore;
            var btn = Ui.Btn("Zurückspielen", async (s, _) =>
            {
                if (!Ui.Confirm($"Stand vom {b.TimeText} ({b.Reason}: {b.Content}) zurückspielen?\nDer aktuelle Stand wird vorher selbst gesichert.")) return;
                await Ui.Guard(async () =>
                {
                    await Backups.Restore(b);   // sichert jede betroffene Datei vorher selbst
                    Refresh(); MainWindow.Instance?.RefreshStatus();
                }, s as Button);
            });
            btn.IsEnabled = any;
            DockPanel.SetDock(btn, Dock.Right); row.Children.Add(btn);
            var line = Ui.Status(any ? Level.Ok : Level.Info, $"{b.TimeText}   {b.Reason}   ·   {(any ? b.Content : "leer")}");
            line.VerticalAlignment = VerticalAlignment.Center; line.Margin = new Thickness(0);
            row.Children.Add(line);
            sp.Children.Add(row);
        }
        if (list.Count > _limit) sp.Children.Add(Ui.Buttons(Ui.Btn($"Ältere anzeigen ({list.Count - _limit} weitere)", (_, _) => { _limit += 50; Refresh(); })));
        Add(Ui.Card("Sicherungen (neueste zuerst)", sp));
    }
}
