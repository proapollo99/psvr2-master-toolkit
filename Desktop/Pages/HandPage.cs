using System.Windows.Controls;
using FramePacer.App.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Platzhalter fuer das Hand- und Fingertracking (entsteht in einem eigenen Projekt).</summary>
public sealed class HandPage : PageBase
{
    public override string Title => "Hand & Finger";
    public override string Subtitle => "Hand- und Fingertracking über die Kameras der Brille";
    public override string Icon => "\uE805";

    protected override void Build()
    {
        var sp = new StackPanel();
        sp.Children.Add(Ui.Status(Level.Info, "Noch nicht eingebaut. Das Hand- und Fingertracking kommt hier dazu, sobald es fertig ist."));
        sp.Children.Add(Ui.Status(Level.Info, "Die Fingersensoren der Controller stellst du auf der Seite „Controller & Vibration“ ein."));
        Add(Ui.Card("Hand- und Fingertracking", sp));
    }
}
