using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Statussymbol fuer Brille oder Controller (wie im SteamVR-Statusfenster) mit Akkuanzeige.</summary>
public sealed class DeviceBadge : StackPanel
{
    static readonly Geometry HmdGeo = Geometry.Parse("M3,7 Q3,5 5,5 H19 Q21,5 21,7 V14 Q21,16 19,16 H15.5 L13.6,13.6 Q12,12.4 10.4,13.6 L8.5,16 H5 Q3,16 3,14 Z");
    static readonly Geometry RingGeo = Geometry.Parse("M12,1.5 A6.5,6.5 0 1 1 11.99,1.5 Z M12,4 A4,4 0 1 0 12.01,4 Z");
    static readonly Geometry GripGeo = Geometry.Parse("M10.3,13.2 H13.7 L14.6,21.5 Q12,22.8 9.4,21.5 Z");

    readonly Canvas _icon = new() { Width = 24, Height = 24 };
    readonly Path _p1 = new(), _p2 = new();
    readonly TextBlock _label = new() { HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 2, 0, 0) };
    readonly TextBlock _state = new() { HorizontalAlignment = HorizontalAlignment.Center, FontSize = 11, FontWeight = FontWeights.SemiBold };
    readonly Border _batOuter = new() { Width = 16, Height = 8, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(1.5), VerticalAlignment = VerticalAlignment.Center };
    readonly Border _batFill = new() { HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(1) };
    readonly TextBlock _batText = new() { Margin = new Thickness(4, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center };
    readonly StackPanel _batRow = new() { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, Margin = new Thickness(0, 3, 0, 0) };

    readonly bool _controller;

    public DeviceBadge(string label, bool controller)
    {
        _controller = controller;
        HorizontalAlignment = HorizontalAlignment.Center;
        _label.Text = label; _label.Style = Ui.S("MutedText");
        _batText.Style = Ui.S("MutedText");
        if (controller) { _p1.Data = RingGeo; _p2.Data = GripGeo; } else _p1.Data = HmdGeo;
        _icon.Children.Add(_p1); _icon.Children.Add(_p2);
        _icon.HorizontalAlignment = HorizontalAlignment.Center;
        _batOuter.Child = _batFill;
        _batRow.Children.Add(_batOuter); _batRow.Children.Add(_batText);
        Children.Add(_icon); Children.Add(_label); Children.Add(_state);
        if (controller) Children.Add(_batRow);
        Update(DeviceInfo.Off(label, "unbekannt"));
    }

    public void Update(DeviceInfo d)
    {
        Brush b = d.State switch
        {
            DevState.Active => Ui.B("Ok"),
            DevState.NoTracking => Ui.B("Warn"),
            DevState.Idle => Ui.B("Text"),
            _ => Ui.B("Muted"),
        };
        _p1.Fill = _p2.Fill = b;
        _icon.Opacity = d.State == DevState.Off ? 0.35 : 1;
        string state = d.State switch
        {
            DevState.Active => "aktiv",
            DevState.NoTracking => "kein Tracking",
            DevState.Idle => _controller ? "verbunden" : "abgesetzt",
            DevState.Standby => "Standby",
            _ => "aus",
        };
        _state.Text = state;
        _state.Foreground = d.State == DevState.Idle ? Ui.B("Text") : b;
        string bat = "";
        if (d.HasBattery && d.State != DevState.Off)
        {
            int pct = (int)Math.Round(d.Battery * 100);
            var bc = d.Charging ? Ui.B("Accent") : pct < 20 ? Ui.B("Bad") : pct < 40 ? Ui.B("Warn") : Ui.B("Muted");
            _batOuter.BorderBrush = Ui.B("Muted");
            _batFill.Background = bc;
            _batFill.Width = Math.Max(1, 12 * Math.Clamp(d.Battery, 0, 1));
            _batText.Text = $"{pct} %";
            _batRow.Opacity = 1;
            bat = $"\nAkku: {pct} %{(d.Charging ? " (lädt)" : "")}";
        }
        else { _batText.Text = "–"; _batFill.Width = 0; _batOuter.BorderBrush = Ui.B("Border"); _batRow.Opacity = 0.5; }
        ToolTip = $"{d.Name}: {state}\n{d.Detail}{bat}";
    }
}
