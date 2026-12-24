using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Gemeinsame Bausteine aller Seiten. Alle Werte kommen aus Theme.xaml.</summary>
public static class Ui
{
    // Beim Beenden kann Application.Current schon weg sein: dann neutral statt Absturz
    public static Brush B(string key) => Application.Current?.Resources[key] as Brush ?? Brushes.Transparent;
    public static Style S(string key) => Application.Current?.Resources[key] as Style;

    public static Brush LevelBrush(Level l) => l switch { Level.Ok => B("Ok"), Level.Warn => B("Warn"), Level.Bad => B("Bad"), _ => B("Muted") };

    /// <summary>Statuszeile: farbiger Punkt + Text (wie [OK]/[!]/[X] der Konsole).</summary>
    public static FrameworkElement Status(Level l, string text)
    {
        var g = new Grid { Margin = new Thickness(0, 0, 0, 6) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(18) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        var dot = new Ellipse { Width = 8, Height = 8, Fill = LevelBrush(l), VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, 5, 0, 0) };
        var t = new TextBlock { Text = text, Foreground = l == Level.Info ? B("Muted") : B("Text") };
        Grid.SetColumn(t, 1);
        g.Children.Add(dot); g.Children.Add(t);
        return g;
    }

    /// <summary>Kennzahl-Kachel: Beschriftung, grosser Wert, Zusatz.</summary>
    public static Border Metric(string label, string value, string sub, Level l = Level.Info)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = label, Style = S("MutedText") });
        sp.Children.Add(new TextBlock { Text = value, Style = S("MetricValue"), Foreground = l == Level.Info ? B("Text") : LevelBrush(l), Margin = new Thickness(0, 4, 0, 2) });
        if (!string.IsNullOrEmpty(sub)) sp.Children.Add(new TextBlock { Text = sub, Style = S("MutedText") });
        return new Border { Style = S("CardBorder"), Child = sp, Margin = new Thickness(0, 0, 12, 12), MinWidth = 180 };
    }

    public static Border Card(string title, UIElement content, string subtitle = null)
    {
        var sp = new StackPanel();
        sp.Children.Add(new TextBlock { Text = title, Style = S("H2"), Margin = new Thickness(0, 0, 0, subtitle == null ? 12 : 2) });
        if (subtitle != null) sp.Children.Add(new TextBlock { Text = subtitle, Style = S("MutedText"), Margin = new Thickness(0, 0, 0, 12) });
        sp.Children.Add(content);
        return new Border { Style = S("CardBorder"), Child = sp };
    }

    /// <summary>Einstellungszeile: Beschriftung links, Steuerelement rechts, Hinweis darunter.</summary>
    public static FrameworkElement Row(string label, UIElement control, string hint = null)
    {
        var g = new Grid { Margin = (Thickness)Application.Current.Resources["RowMargin"] };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(230) });
        g.ColumnDefinitions.Add(new ColumnDefinition());
        g.RowDefinitions.Add(new RowDefinition()); g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        var l = new TextBlock { Text = label, Style = S("Label") };
        g.Children.Add(l);
        if (control is Button single) single.HorizontalAlignment = HorizontalAlignment.Left;   // Knopf nicht auf Spaltenbreite ziehen
        Grid.SetColumn((UIElement)control, 1); g.Children.Add(control);
        if (hint != null)
        {
            var h = new TextBlock { Text = hint, Style = S("MutedText"), Margin = new Thickness(0, 4, 0, 0) };
            Grid.SetColumn(h, 1); Grid.SetRow(h, 1); g.Children.Add(h);
        }
        return g;
    }

    /// <summary>Behaltene Elemente vor dem Neuaufbau vom alten Panel loesen.</summary>
    public static void Detach(params FrameworkElement[] items)
    {
        foreach (var e in items) if (e.Parent is Panel p) p.Children.Remove(e);
    }

    public static WrapPanel Buttons(params UIElement[] items)
    {
        var w = new WrapPanel { Margin = new Thickness(0, 6, 0, 0) };
        foreach (var i in items) w.Children.Add(i);
        return w;
    }

    public static Button Btn(string text, RoutedEventHandler click, bool primary = false, string tip = null)
    {
        var b = new Button { Content = text, ToolTip = tip };
        if (primary) b.Style = S("PrimaryButton");
        b.Click += click;
        return b;
    }

    /// <summary>Segmentauswahl (eine Option aktiv). Gibt das Panel zurueck; Auswahl ueber Tag.</summary>
    public static StackPanel Segments(string group, IEnumerable<(string text, object tag)> options, object selected, Action<object> changed)
    {
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        var name = group + Guid.NewGuid();   // eigene Gruppe je Panel
        foreach (var (text, tag) in options)
        {
            var r = new RadioButton { Content = text, Tag = tag, GroupName = name, Style = S("Segment"), IsChecked = Equals(tag, selected) };
            r.Checked += (_, _) => changed(tag);
            sp.Children.Add(r);
        }
        return sp;
    }

    /// <summary>Stufenloser Regler mit Wertanzeige, „Übernehmen“- und „Standard“-Knopf. needApply=false: reiner Eingabewert ohne Wirkung auf Dateien, wird sofort übernommen. Sonst wird der Wert erst beim Klick auf
    /// „Übernehmen“ angewendet (commit) – beim Ziehen passiert nichts, so entsteht keine Sicherung pro Bewegung.</summary>
    public static FrameworkElement Tune(double min, double max, double value, double step, Func<double, string> fmt, Action<double> commit, double? standard = null, bool needApply = true)
    {
        value = Math.Clamp(value, min, max);
        var sl = new Slider { Minimum = min, Maximum = max, Value = value, SmallChange = step, LargeChange = step * 5, TickFrequency = step, IsSnapToTickEnabled = true, Style = S("TuneSlider"), VerticalAlignment = VerticalAlignment.Center };
        var tb = new TextBlock { Text = fmt(value), MinWidth = 72, Margin = new Thickness(10, 0, 6, 0), VerticalAlignment = VerticalAlignment.Center, FontWeight = FontWeights.SemiBold };
        double applied = value;
        double Cur() => Math.Round(sl.Value / step) * step;
        Button ok = null, std = null;
        void State()
        {
            ok.IsEnabled = Math.Abs(Cur() - applied) >= step / 2;
            tb.Text = fmt(sl.Value) + (ok.IsEnabled ? " *" : "");
            if (std != null) std.IsEnabled = Math.Abs(sl.Value - standard.Value) >= step / 2;
        }
        ok = Btn("Übernehmen", (_, _) =>
        {
            double v = Cur();
            if (Math.Abs(v - applied) < step / 2) return;
            applied = v; commit(v); State();
        }, true, "Wert jetzt anwenden (* = noch nicht übernommen)");
        sl.ValueChanged += (_, _) => { if (!needApply) { applied = Cur(); commit(applied); tb.Text = fmt(sl.Value); if (std != null) std.IsEnabled = Math.Abs(sl.Value - standard.Value) >= step / 2; } else State(); };
        var sp = new StackPanel { Orientation = Orientation.Horizontal };
        sp.Children.Add(sl); sp.Children.Add(tb); if (needApply) sp.Children.Add(ok);
        if (standard is double d)
        {
            std = Btn("Standard", (_, _) => sl.Value = d, false, "Regler auf den Standardwert stellen (danach „Übernehmen“)");
            sp.Children.Add(std);
        }
        if (needApply) State(); else if (std != null) std.IsEnabled = Math.Abs(value - standard.Value) >= step / 2;
        return sp;
    }

    public static CheckBox Switch(string text, bool on, Action<bool> changed)
    {
        var c = new CheckBox { Content = text, IsChecked = on, Style = S("Switch") };
        c.Checked += (_, _) => changed(true); c.Unchecked += (_, _) => changed(false);
        return c;
    }

    public static string N(double v, int d = 1) => v.ToString("F" + d, CultureInfo.GetCultureInfo("de-DE"));

    /// <summary>Fehler einer Aktion: Protokoll + Meldung, nie still.</summary>
    public static async Task Guard(Func<Task> action, Button disable = null)
    {
        if (disable != null) disable.IsEnabled = false;
        try { await action(); }
        catch (Exception ex) { AppLog.Bad(ex.Message); MessageBox.Show(ex.Message, "PSVR2 Master Toolkit", MessageBoxButton.OK, MessageBoxImage.Warning); }
        finally { if (disable != null) disable.IsEnabled = true; }
    }

    public static bool Confirm(string text) =>
        MessageBox.Show(text, "PSVR2 Master Toolkit", MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes;
}

/// <summary>Live-Diagramm der GPU-Zeit je Frame mit Budgetlinie.</summary>
public sealed class FrameChart : FrameworkElement
{
    readonly float[] _buf = new float[720];
    int _count, _head;
    double _budget = 1000.0 / 120;

    public void Clear() { _count = 0; _head = 0; InvalidateVisual(); }

    public void Push(float[] values, double budget)
    {
        _budget = budget;
        foreach (var v in values) { _buf[_head] = v; _head = (_head + 1) % _buf.Length; if (_count < _buf.Length) _count++; }
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc)
    {
        double w = ActualWidth, h = ActualHeight;
        dc.DrawRectangle(Ui.B("Panel"), new Pen(Ui.B("Border"), 1), new Rect(0, 0, w, h));
        double max = Math.Max(_budget * 2, 4);
        double Y(double ms) => h - Math.Min(ms, max) / max * (h - 4) - 2;
        var budgetPen = new Pen(Ui.B("Warn"), 1) { DashStyle = DashStyles.Dash };
        dc.DrawLine(budgetPen, new Point(0, Y(_budget)), new Point(w, Y(_budget)));
        var lbl = new FormattedText($"Budget {Ui.N(_budget, 1)} ms", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
            new Typeface("Segoe UI"), 11, Ui.B("Warn"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
        dc.DrawText(lbl, new Point(6, Math.Max(0, Y(_budget) - 15)));
        if (_count < 2) return;
        double step = w / (_buf.Length - 1);
        var ok = new StreamGeometry(); var over = new List<Point>();
        using (var g = ok.Open())
        {
            int start = (_head - _count + _buf.Length) % _buf.Length;
            for (int i = 0; i < _count; i++)
            {
                float v = _buf[(start + i) % _buf.Length];
                var p = new Point(w - (_count - 1 - i) * step, Y(v));
                if (i == 0) g.BeginFigure(p, false, false); else g.LineTo(p, true, false);
                if (v > _budget) over.Add(p);
            }
        }
        dc.DrawGeometry(null, new Pen(Ui.B("Accent"), 1.4), ok);
        foreach (var p in over) dc.DrawEllipse(Ui.B("Bad"), null, p, 1.8, 1.8);
    }
}
