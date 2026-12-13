using System.Windows;
using System.Windows.Controls;

namespace FramePacer.App.Pages;

/// <summary>Seitenrahmen: Titel/Untertitel fuer die Kopfzeile, scrollbarer Inhalt, Neuaufbau bei Aufruf.</summary>
public abstract class PageBase : UserControl
{
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    public abstract string Icon { get; }
    protected readonly StackPanel Body = new();
    readonly ScrollViewer _scroll;

    protected PageBase()
    {
        _scroll = new ScrollViewer { Content = Body, Padding = new Thickness(28, 6, 28, 20) };
        Content = _scroll;
    }

    /// <summary>Inhalt neu aufbauen (beim Oeffnen der Seite und nach Aenderungen).</summary>
    public void Refresh()
    {
        var off = _scroll.VerticalOffset;
        Body.Children.Clear();
        try { Build(); }
        catch (Exception ex) { Body.Children.Add(Controls.Ui.Status(Core.Level.Bad, "Seite konnte nicht geladen werden: " + ex.Message)); }
        _scroll.ScrollToVerticalOffset(off);
    }

    protected abstract void Build();
    protected void Add(UIElement e) => Body.Children.Add(e);
    public virtual void OnShown() => Refresh();
}
