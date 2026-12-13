using System.Globalization;
using System.Windows;
using System.Windows.Media;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Blick durch die Brille: Mitte + vier Ecken (je eine Kamera). Zielbereich hervorgehoben mit Fortschritt,
/// erledigte Bereiche mit Haken, Controller als Punkte L/R an ihrer echten Position.</summary>
public sealed class ZoneMap : FrameworkElement
{
    const double AzMax = 60, ElMax = 45, Center = 15;   // Grad
    CameraZoneTest.Progress _p;

    public void Show(CameraZoneTest.Progress p) { _p = p; InvalidateVisual(); }

    Point Map(double az, double el, Rect r) =>
        new(r.Left + (Math.Clamp(az, -AzMax, AzMax) + AzMax) / (2 * AzMax) * r.Width, r.Top + (ElMax - Math.Clamp(el, -ElMax, ElMax)) / (2 * ElMax) * r.Height);

    protected override void OnRender(DrawingContext dc)
    {
        var r = new Rect(0, 0, ActualWidth, ActualHeight);
        if (r.Width < 10) return;
        dc.DrawRoundedRectangle(Ui.B("Panel"), new Pen(Ui.B("Border"), 1), r, 10, 10);
        var c = Map(0, 0, r);
        var cTL = Map(-Center, Center, r); var cBR = Map(Center, -Center, r);
        var centerRect = new Rect(cTL, cBR);
        var quads = new Dictionary<string, Rect>
        {
            ["Oben links"] = new Rect(r.TopLeft, c), ["Oben rechts"] = new Rect(new Point(c.X, r.Top), new Point(r.Right, c.Y)),
            ["Unten links"] = new Rect(new Point(r.Left, c.Y), new Point(c.X, r.Bottom)), ["Unten rechts"] = new Rect(c, r.BottomRight),
        };
        var dpi = VisualTreeHelper.GetDpi(this).PixelsPerDip;

        void Zone(string name, Rect zr, bool isCenter)
        {
            bool target = _p != null && !_p.Finished && _p.Target == name;
            bool done = _p?.Done.Contains(name) == true, skip = _p?.Skipped.Contains(name) == true;
            var inset = Rect.Inflate(zr, -4, -4);
            Brush fill = done ? WithAlpha(Ui.B("Ok"), 60) : skip ? WithAlpha(Ui.B("Warn"), 50) : Ui.B("Card");
            var pen = target ? new Pen(_p.InZone ? Ui.B("Ok") : Ui.B("Accent"), 3) : new Pen(Ui.B("Border"), 1);
            dc.DrawRoundedRectangle(fill, pen, inset, 8, 8);
            if (target && _p.Need > 0)
            {
                // Fortschritt als Fuellung von unten
                double f = Math.Clamp(_p.Counted / _p.Need, 0, 1);
                var pr = new Rect(inset.Left + 2, inset.Bottom - 2 - (inset.Height - 4) * f, inset.Width - 4, (inset.Height - 4) * f);
                if (pr.Height > 0.5) dc.DrawRoundedRectangle(WithAlpha(_p.InZone ? Ui.B("Ok") : Ui.B("Accent"), 70), null, pr, 6, 6);
            }
            string label = name + (done ? "  ✓" : skip ? "  –" : "");
            var ft = new FormattedText(label, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, new Typeface("Segoe UI Semibold"), isCenter ? 13 : 15,
                target ? Ui.B("Text") : done ? Ui.B("Ok") : Ui.B("Muted"), dpi);
            var pos = isCenter ? new Point(inset.Left + (inset.Width - ft.Width) / 2, inset.Top + 6)
                               : new Point(name.EndsWith("links") ? inset.Left + 12 : inset.Right - 12 - ft.Width, name.StartsWith("Oben") ? inset.Top + 10 : inset.Bottom - 10 - ft.Height);
            dc.DrawText(ft, pos);
            if (target)
            {
                var sec = new FormattedText($"{Math.Min(_p.Counted, _p.Need):F0} / {_p.Need:F0} s", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI"), isCenter ? 12 : 14, _p.InZone ? Ui.B("Ok") : Ui.B("Muted"), dpi);
                dc.DrawText(sec, new Point(pos.X, pos.Y + ft.Height + 2));
            }
        }

        foreach (var (name, zr) in quads) Zone(name, zr, false);
        dc.DrawRoundedRectangle(Ui.B("Panel"), null, Rect.Inflate(centerRect, 2, 2), 10, 10);
        Zone("Mitte", centerRect, true);

        // Blickrichtung (Fadenkreuz)
        var cross = new Pen(Ui.B("Muted"), 1) { DashStyle = DashStyles.Dot };
        dc.DrawLine(cross, new Point(c.X, r.Top + 4), new Point(c.X, r.Bottom - 4));
        dc.DrawLine(cross, new Point(r.Left + 4, c.Y), new Point(r.Right - 4, c.Y));

        // Controller
        if (_p?.Controllers != null)
            foreach (var d in _p.Controllers)
            {
                if (d.Zone == null && Math.Abs(d.Az) > AzMax + 30) continue;   // hinter dem Kopf: nicht zeichnen
                var pt = Map(d.Az, d.El, r);
                var col = d.Tracked ? (d.Zone == _p.Target ? Ui.B("Ok") : Ui.B("Accent")) : Ui.B("Warn");
                dc.DrawEllipse(col, new Pen(Ui.B("Text"), 2), pt, 13, 13);
                var lt = new FormattedText(d.Name.StartsWith("Linker") ? "L" : "R", CultureInfo.CurrentCulture, FlowDirection.LeftToRight,
                    new Typeface("Segoe UI Semibold"), 14, Brushes.White, dpi);
                dc.DrawText(lt, new Point(pt.X - lt.Width / 2, pt.Y - lt.Height / 2));
            }
    }

    static Brush WithAlpha(Brush b, byte a) => b is SolidColorBrush s ? new SolidColorBrush(Color.FromArgb(a, s.Color.R, s.Color.G, s.Color.B)) : b;
}
