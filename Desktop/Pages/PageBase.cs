using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using FramePacer.Core;

namespace FramePacer.App.Pages;

/// <summary>Seitenrahmen: Titel/Untertitel fuer die Kopfzeile, scrollbarer Inhalt, Neuaufbau bei Aufruf.</summary>
public abstract class PageBase : UserControl
{
    public abstract string Title { get; }
    public abstract string Subtitle { get; }
    public abstract string Icon { get; }
    protected readonly StackPanel Body = new();
    readonly ScrollViewer _scroll;

    protected const string Sec = "playstation_vr2_ex";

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
    /// <summary>SteamVR beendet sich: laufende Tests abbrechen.</summary>
    public virtual void OnSteamVrQuit() { }

    /// <summary>Graut aus, was es nur mit unserem Treiber gibt, solange der Original-Treiber aktiv ist.</summary>
    protected static T OwnOnly<T>(T element) where T : UIElement
    {
        if (ToolkitGuard.Official) { element.IsEnabled = false; element.Opacity = 0.4; }
        return element;
    }

    protected void Set(string key, int value, int def, string reason) =>
        Write(key, value, value == def, $"{reason}-{value}", $"{reason} = {value}");

    protected void SetBool(string key, bool value, bool def, string reason) =>
        Write(key, value, value == def, $"{reason}-{(value ? "an" : "aus")}", $"{reason} {(value ? "an" : "aus")}");

    void Write(string key, JsonNode value, bool isDefault, string backup, string log) => _ = Controls.Ui.Guard(async () =>
    {
        await Task.Run(() => VrConfig.Update(backup, c =>
        {
            var x = VrConfig.Section(c, Sec, true);
            if (isDefault) x.Remove(key); else x[key] = value;
        }));
        AppLog.Ok($"Controller & Vibration: {log}.");
        Refresh();
    });
}
