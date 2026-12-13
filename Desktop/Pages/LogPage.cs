using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Protokoll aller Aktionen dieser Sitzung (zusätzlich in PSVR2-Master-Toolkit.log).</summary>
public sealed class LogPage : PageBase
{
    public override string Title => "Protokoll";
    public override string Subtitle => "Was das PSVR2 Master Toolkit in dieser Sitzung getan hat";
    public override string Icon => "";

    StackPanel _lines;

    public LogPage()
    {
        AppLog.Added += e => { if (_lines != null && IsVisible) _lines.Children.Add(Ui.Status(e.Level, $"{e.TimeText}  {e.Text}")); };
    }

    protected override void Build()
    {
        var file = Paths.LogFile;
        Add(Ui.Buttons(
            Ui.Btn("Protokolldatei öffnen", (_, _) => { if (File.Exists(file)) Process.Start(new ProcessStartInfo(file) { UseShellExecute = true }); }),
            Ui.Btn("Ansicht leeren", (_, _) => { AppLog.Entries.Clear(); Refresh(); })));
        _lines = new StackPanel { Margin = new Thickness(0, 12, 0, 0) };
        foreach (var e in AppLog.Entries.TakeLast(500)) _lines.Children.Add(Ui.Status(e.Level, $"{e.TimeText}  {e.Text}"));
        if (AppLog.Entries.Count == 0) _lines.Children.Add(Ui.Status(Level.Info, "Noch keine Einträge."));
        Add(Ui.Card("Einträge", _lines));
    }
}
