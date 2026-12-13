using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Editor fuer eine eigene Aussparungsform: Zeichenflaeche = Blickfeld (0..1), darin das Vieleck der Aussparung an ihrer Stelle und Groesse.
/// Maus: Griff ziehen, Klick auf Kante oder leere Stelle fuegt einen Punkt ein (max. 16), Rechtsklick auf einen Griff loescht ihn (min. 3).
/// Tastatur: Tab fokussiert, Bild auf/ab waehlt den Punkt, Pfeile verschieben (Umschalt = grob), Einfg fuegt ein, Entf loescht. Darunter Voreinstellungen.</summary>
public sealed class ShapeEditor : StackPanel
{
    public static readonly (string Name, (double X, double Y)[] Points)[] Presets =
    {
        ("Rechteck", new[] { (-0.5, -0.5), (0.5, -0.5), (0.5, 0.5), (-0.5, 0.5) }),
        ("Ellipse", Enumerable.Range(0, 12).Select(i => (R(0.5 * Math.Cos(i * Math.PI / 6)), R(0.5 * Math.Sin(i * Math.PI / 6)))).ToArray()),
        ("Dreieck", new[] { (0.0, -0.5), (0.5, 0.5), (-0.5, 0.5) }),
        ("Sechseck", CustomRegion.Hexagon),
        ("Stern", Enumerable.Range(0, 10).Select(i => { var a = -Math.PI / 2 + i * Math.PI / 5; var r = i % 2 == 0 ? 0.5 : 0.19; return (R(r * Math.Cos(a)), R(r * Math.Sin(a))); }).ToArray()),
    };

    static double R(double v) => Math.Round(v, 3);

    readonly Surface _s = new();

    /// <summary>Punkte oder Lage geaendert (auch waehrend des Ziehens).</summary>
    public event Action Changed;

    /// <summary>Freihand-Strich fertig: Punkte im Blickfeldanteil 0..1 (y von oben). Der Aufrufer macht daraus die Form (MixedReality.FromStroke).</summary>
    public event Action<IList<(double X, double Y)>> StrokeDone;
    readonly Button _free;

    public ShapeEditor()
    {
        Children.Add(_s);
        _s.Changed += () => Changed?.Invoke();
        var presets = Ui.Buttons(Presets.Select(p => (UIElement)Ui.Btn(p.Name, (_, _) => { SetPoints(p.Points); Changed?.Invoke(); }, false, $"Form „{p.Name}“ als Ausgangspunkt übernehmen")).ToArray());
        _free = Ui.Btn("Freihand zeichnen", (_, _) => Freehand(!_s.Freehand), false, "Maustaste halten und den Umriss nachfahren; beim Loslassen wird daraus die Form (Mitte, Breite und Höhe ergeben sich aus dem Strich)");
        presets.Children.Insert(0, _free);
        presets.Width = Surface.W;
        Children.Add(presets);
        _s.Stroke += pts => { Freehand(false); StrokeDone?.Invoke(pts); };
    }

    void Freehand(bool on)
    {
        _s.Freehand = on;
        _free.Content = on ? "Freihand: Umriss nachfahren …" : "Freihand zeichnen";
    }

    public IReadOnlyList<(double X, double Y)> Points => _s.Pts;
    public bool Dragging => _s.Drag;

    /// <summary>Ersetzt die Punkte (3..16, sonst Sechseck), ohne Changed auszuloesen.</summary>
    public void SetPoints(IEnumerable<(double X, double Y)> pts) => _s.Load(pts);

    /// <summary>Lage und Groesse der Aussparung im Blickfeld (Mitte x, y; Breite, Hoehe; je 0..1).</summary>
    public void SetBox(double x, double y, double w, double h) { _s.Bx = x; _s.By = y; _s.Bw = w; _s.Bh = h; _s.InvalidateVisual(); }

    sealed class Surface : FrameworkElement
    {
        public const double W = 360, H = 270, Pad = 12, Grip = 6, HitRadius = 11;
        public readonly List<(double X, double Y)> Pts = new(CustomRegion.Hexagon);
        public double Bx = 0.5, By = 0.5, Bw = 0.4, Bh = 0.3;
        public bool Drag;
        bool _free;
        List<(double X, double Y)> _stroke;
        public event Action Changed;
        public event Action<IList<(double X, double Y)>> Stroke;

        public bool Freehand
        {
            get => _free;
            set { _free = value; _stroke = null; Cursor = value ? Cursors.Pen : Cursors.Cross; InvalidateVisual(); }
        }

        (double X, double Y) ToField(Point m) => (Math.Clamp((m.X - Pad) / Iw, 0, 1), Math.Clamp((m.Y - Pad) / Ih, 0, 1));
        int _sel;

        public Surface()
        {
            Width = W; Height = H; Focusable = true; FocusVisualStyle = null; ClipToBounds = true; Cursor = Cursors.Cross;
            Margin = new Thickness(0);
            AutomationProperties.SetName(this, "Formeditor: Eckpunkte der eigenen Aussparung");
            var help = "Pfeiltasten verschieben den gewählten Punkt (Umschalt = grob), Bild auf und Bild ab wählen den Punkt, Einfügen fügt einen Punkt ein, Entfernen löscht ihn. Mit der Maus: Griff ziehen, Klick fügt einen Punkt ein, Rechtsklick auf einen Griff löscht ihn. 3 bis 16 Punkte.";
            AutomationProperties.SetHelpText(this, help);
            ToolTip = help;
            Status();
        }

        double Iw => W - 2 * Pad;
        double Ih => H - 2 * Pad;
        Point ToScreen((double X, double Y) p) => new(Pad + (Bx + p.X * Bw) * Iw, Pad + (By + p.Y * Bh) * Ih);

        (double X, double Y) ToPoint(Point m) =>
            (Math.Clamp(R(((m.X - Pad) / Iw - Bx) / Bw), -0.5, 0.5), Math.Clamp(R(((m.Y - Pad) / Ih - By) / Bh), -0.5, 0.5));

        public void Load(IEnumerable<(double X, double Y)> pts)
        {
            var l = pts?.ToList();
            if (l == null || l.Count is < 3 or > 16 || l.Any(p => !double.IsFinite(p.X) || !double.IsFinite(p.Y))) l = CustomRegion.Hexagon.ToList();
            Pts.Clear(); Pts.AddRange(l.Select(p => (Math.Clamp(R(p.X), -0.5, 0.5), Math.Clamp(R(p.Y), -0.5, 0.5))));
            _sel = Math.Min(_sel, Pts.Count - 1);
            Status(); InvalidateVisual();
        }

        void Status()
        {
            var p = Pts[_sel];
            AutomationProperties.SetItemStatus(this, $"Punkt {_sel + 1} von {Pts.Count}, x {p.X:0.00}, y {p.Y:0.00}".Replace('.', ','));
        }

        void Edited() { Status(); InvalidateVisual(); Changed?.Invoke(); }

        int Hit(Point m)
        {
            int best = -1; double bd = HitRadius;
            for (int i = 0; i < Pts.Count; i++) { var d = (ToScreen(Pts[i]) - m).Length; if (d <= bd) { bd = d; best = i; } }
            return best;
        }

        int InsertNear(Point m)
        {
            int at = 0; double bd = double.MaxValue;
            for (int i = 0; i < Pts.Count; i++)
            {
                Point a = ToScreen(Pts[i]), b = ToScreen(Pts[(i + 1) % Pts.Count]);
                var ab = b - a; var len2 = ab.LengthSquared;
                var t = len2 < 1e-9 ? 0 : Math.Clamp(((m - a) * ab) / len2, 0, 1);
                var d = (m - (a + ab * t)).Length;
                if (d < bd) { bd = d; at = i + 1; }
            }
            Pts.Insert(at, ToPoint(m));
            return at;
        }

        bool Remove(int i)
        {
            if (Pts.Count <= 3) return false;
            Pts.RemoveAt(i);
            _sel = Math.Min(i, Pts.Count - 1);
            Edited();
            return true;
        }

        protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            if (_free)
            {
                _stroke = new() { ToField(e.GetPosition(this)) }; Drag = true; CaptureMouse(); e.Handled = true; InvalidateVisual();
                return;
            }
            var m = e.GetPosition(this); int h = Hit(m); bool added = h < 0;
            e.Handled = true;
            if (added)
            {
                if (Pts.Count >= 16) return;
                h = InsertNear(m);
            }
            _sel = h; Drag = true; CaptureMouse();
            if (added) Edited(); else { Status(); InvalidateVisual(); }
        }

        protected override void OnMouseMove(MouseEventArgs e)
        {
            if (!Drag || !IsMouseCaptured) return;
            if (_stroke != null)
            {
                var f = ToField(e.GetPosition(this)); var l = _stroke[^1];
                if ((f.X - l.X) * Iw * (f.X - l.X) * Iw + (f.Y - l.Y) * Ih * (f.Y - l.Y) * Ih >= 9) { _stroke.Add(f); InvalidateVisual(); }   // mindestens 3 Pixel Abstand
                return;
            }
            var p = ToPoint(e.GetPosition(this));
            if (p == Pts[_sel]) return;
            Pts[_sel] = p; Edited();
        }

        protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e)
        {
            if (!Drag) return;
            Drag = false; ReleaseMouseCapture();
            var st = _stroke; _stroke = null; InvalidateVisual();
            if (st != null) Stroke?.Invoke(st);
        }

        protected override void OnLostMouseCapture(MouseEventArgs e) { Drag = false; if (_stroke != null) { _stroke = null; InvalidateVisual(); } }

        protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
        {
            Focus();
            int h = Hit(e.GetPosition(this));
            if (h >= 0) Remove(h);
            e.Handled = true;
        }

        protected override void OnKeyDown(KeyEventArgs e)
        {
            double st = Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? 0.05 : 0.01;
            void Move(double dx, double dy) { var p = Pts[_sel]; Pts[_sel] = (Math.Clamp(R(p.X + dx), -0.5, 0.5), Math.Clamp(R(p.Y + dy), -0.5, 0.5)); Edited(); }
            switch (e.Key)
            {
                case Key.Left: Move(-st, 0); break;
                case Key.Right: Move(st, 0); break;
                case Key.Up: Move(0, -st); break;
                case Key.Down: Move(0, st); break;
                case Key.PageDown: _sel = (_sel + 1) % Pts.Count; Status(); InvalidateVisual(); break;
                case Key.PageUp: _sel = (_sel + Pts.Count - 1) % Pts.Count; Status(); InvalidateVisual(); break;
                case Key.Delete: Remove(_sel); break;
                case Key.Insert:
                    if (Pts.Count < 16)
                    {
                        Point a = new(Pts[_sel].X, Pts[_sel].Y), b = new(Pts[(_sel + 1) % Pts.Count].X, Pts[(_sel + 1) % Pts.Count].Y);
                        Pts.Insert(++_sel, (R((a.X + b.X) / 2), R((a.Y + b.Y) / 2)));
                        Edited();
                    }
                    break;
                default: return;
            }
            e.Handled = true;
        }

        protected override void OnGotKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();
        protected override void OnLostKeyboardFocus(KeyboardFocusChangedEventArgs e) => InvalidateVisual();

        protected override void OnRender(DrawingContext dc)
        {
            dc.DrawRectangle(Ui.B("Panel"), new Pen(Ui.B("Border"), 1), new Rect(0.5, 0.5, W - 1, H - 1));
            var field = new Rect(Pad, Pad, Iw, Ih);
            var thin = new Pen(Ui.B("Border"), 1) { DashStyle = DashStyles.Dot };
            for (int i = 1; i < 3; i++)
            {
                dc.DrawLine(thin, new Point(Pad + Iw * i / 3, Pad), new Point(Pad + Iw * i / 3, Pad + Ih));
                dc.DrawLine(thin, new Point(Pad, Pad + Ih * i / 3), new Point(Pad + Iw, Pad + Ih * i / 3));
            }
            dc.DrawRectangle(null, new Pen(Ui.B("Muted"), 1), field);
            dc.DrawRectangle(null, new Pen(Ui.B("Muted"), 1) { DashStyle = DashStyles.Dash },
                new Rect(Pad + (Bx - Bw / 2) * Iw, Pad + (By - Bh / 2) * Ih, Bw * Iw, Bh * Ih));
            var lbl = new FormattedText("Blickfeld", System.Globalization.CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI"), 11, Ui.B("Muted"), VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(lbl, new Point(Pad + 4, Pad + 2));

            var g = new StreamGeometry { FillRule = FillRule.EvenOdd };   // selbstschneidend: doppelt umschlossene Flaechen bleiben offen (wie im Layer)
            using (var c = g.Open())
            {
                c.BeginFigure(ToScreen(Pts[0]), true, true);
                for (int i = 1; i < Pts.Count; i++) c.LineTo(ToScreen(Pts[i]), true, false);
            }
            var fill = Ui.B("Accent").CloneCurrentValue(); fill.Opacity = 0.3;
            dc.DrawGeometry(fill, new Pen(Ui.B("Accent"), 2) { LineJoin = PenLineJoin.Round }, g);
            for (int i = 0; i < Pts.Count; i++)
                dc.DrawEllipse(i == _sel ? Ui.B("Accent") : Ui.B("Text"), new Pen(i == _sel ? Ui.B("Text") : Ui.B("Accent"), 2), ToScreen(Pts[i]), Grip, Grip);
            if (_stroke != null)
            {
                var pen = new Pen(Ui.B("Warn"), 2) { LineJoin = PenLineJoin.Round };
                for (int i = 1; i < _stroke.Count; i++) dc.DrawLine(pen, new Point(Pad + _stroke[i - 1].X * Iw, Pad + _stroke[i - 1].Y * Ih), new Point(Pad + _stroke[i].X * Iw, Pad + _stroke[i].Y * Ih));
                foreach (var q in _stroke) dc.DrawEllipse(Ui.B("Warn"), null, new Point(Pad + q.X * Iw, Pad + q.Y * Ih), 2.5, 2.5);
            }
            if (IsKeyboardFocused) dc.DrawRectangle(null, new Pen(Ui.B("Accent"), 2), new Rect(1, 1, W - 2, H - 2));
        }
    }
}
