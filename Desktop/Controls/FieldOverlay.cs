using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Grosse Bildflaeche in der Brille (SteamVR-Overlay, folgt dem Kopf, 1 m vor den Augen, fuellt fast das ganze Sichtfeld):
/// Farbflaechen fuer den Pixeltest, Schaerfe-Gitter und Blickziele fuer den Eye-Tracking-Test. Nur auf dem UI-Thread benutzen.</summary>
public sealed class FieldOverlay : IDisposable
{
    public const double Distance = 1.0, Width = 2.6;     // Meter -> ca. ±52° Sichtfeld
    const int Px = 512;
    ulong _handle; bool _held, _shown;
    string _lastSig;
    public string LastError { get; private set; }

    /// <summary>Waagrechter/senkrechter Winkel -> Position auf der Flaeche (0..1).</summary>
    public static Point AngleToUv(double azDeg, double elDeg) =>
        new(0.5 + Math.Tan(azDeg * Math.PI / 180) * Distance / Width, 0.5 - Math.Tan(elDeg * Math.PI / 180) * Distance / Width);

    public void ShowColor(Color c, string caption) => Render("c" + c + caption, dc =>
    {
        dc.DrawRectangle(new SolidColorBrush(c), null, new Rect(0, 0, Px, Px));
        Caption(dc, caption, c.R + c.G + c.B > 380 ? Colors.Black : Colors.White, false);
    });

    /// <summary>Feines Gitter mit Schrift zum Beurteilen der Schaerfe (IPD-Rad-Test).</summary>
    public void ShowGrid(string big, string caption) => Render("g" + big + caption, dc =>
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(16, 18, 22)), null, new Rect(0, 0, Px, Px));
        var thin = new Pen(new SolidColorBrush(Color.FromRgb(90, 96, 110)), 0.6);
        for (int i = 0; i <= Px; i += 16) { dc.DrawLine(thin, new Point(i, 0), new Point(i, Px)); dc.DrawLine(thin, new Point(0, i), new Point(Px, i)); }
        var white = new Pen(Brushes.White, 1.2);
        dc.DrawEllipse(null, white, new Point(Px / 2, Px / 2), 60, 60);
        dc.DrawLine(white, new Point(Px / 2 - 80, Px / 2), new Point(Px / 2 + 80, Px / 2));
        dc.DrawLine(white, new Point(Px / 2, Px / 2 - 80), new Point(Px / 2, Px / 2 + 80));
        Text(dc, big, 40, Colors.White, new Point(Px / 2, Px / 2 - 130), true);
        Text(dc, "Feine Schrift: Ist sie scharf, sitzt die Brille richtig.", 9, Colors.White, new Point(Px / 2, Px / 2 + 92), false);
        Caption(dc, caption, Colors.White, true);
    });

    /// <summary>Blickziel an Position uv (0..1), dazu kleine Mitte-Markierung.</summary>
    public void ShowTarget(Point uv, string caption, bool eyesClosed = false) => Render($"t{uv}{caption}{eyesClosed}", dc =>
    {
        dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(20, 22, 28)), null, new Rect(0, 0, Px, Px));
        if (!eyesClosed)
        {
            var p = new Point(uv.X * Px, uv.Y * Px);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(76, 194, 255)), null, p, 11, 11);
            dc.DrawEllipse(null, new Pen(Brushes.White, 2), p, 20, 20);
            dc.DrawEllipse(Brushes.White, null, p, 3, 3);
        }
        Caption(dc, caption, Colors.White, true);
    });

    static void Caption(DrawingContext dc, string text, Color fg, bool top)
    {
        if (string.IsNullOrEmpty(text)) return;
        Text(dc, text, 15, fg, new Point(Px / 2, top ? 150 : Px - 160), false);
    }

    static void Text(DrawingContext dc, string text, double size, Color fg, Point center, bool bold)
    {
        var ft = new FormattedText(text, CultureInfo.GetCultureInfo("de-DE"), FlowDirection.LeftToRight,
            new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, bold ? FontWeights.Bold : FontWeights.SemiBold, FontStretches.Normal),
            size, new SolidColorBrush(fg), 1.0) { MaxTextWidth = 300, TextAlignment = TextAlignment.Center };
        dc.DrawText(ft, new Point(center.X - 150, center.Y - ft.Height / 2));
    }

    void Render(string sig, Action<DrawingContext> draw)
    {
        try
        {
            if (!Ensure()) return;
            if (sig == _lastSig && _shown) return;
            _lastSig = sig;
            var dv = new DrawingVisual();
            using (var dc = dv.RenderOpen()) draw(dc);
            var bmp = new RenderTargetBitmap(Px, Px, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(dv);
            var px = new byte[Px * Px * 4];
            bmp.CopyPixels(px, Px * 4, 0);
            for (int i = 0; i < px.Length; i += 4) { (px[i], px[i + 2]) = (px[i + 2], px[i]); }   // BGRA -> RGBA (Flaeche ist deckend)
            var h = GCHandle.Alloc(px, GCHandleType.Pinned);
            try { int e = FramePacer.OpenVR.OverlayRaw(_handle, h.AddrOfPinnedObject(), Px, Px); if (e != 0) LastError = "Bild nicht übernommen (Fehler " + e + ")"; }
            finally { h.Free(); }
            if (!_shown) { FramePacer.OpenVR.OverlayShow(_handle); _shown = true; }
        }
        catch (Exception ex) { LastError = ex.Message; }
    }

    bool Ensure()
    {
        if (_handle != 0 && FramePacer.OpenVR.OverlayAvailable) return true;
        if (!SteamVr.Running) { LastError = "SteamVR läuft nicht"; return false; }
        if (!_held) { if (!VrLink.Acquire(out var err)) { LastError = err; return false; } _held = true; }
        if (!FramePacer.OpenVR.OverlayAvailable) { LastError = "SteamVR bietet keine Einblendungen"; return false; }
        int e = FramePacer.OpenVR.OverlayCreate("psvr2tools.feld", "PSVR2 Master Toolkit Testbild", out _handle);
        if (e != 0 || _handle == 0) { LastError = "Einblendung abgelehnt (Fehler " + e + ")"; _handle = 0; return false; }
        FramePacer.OpenVR.OverlayWidth(_handle, (float)Width);
        FramePacer.OpenVR.OverlayFlag(_handle, FramePacer.OpenVR.OverlayFlagSortWithNonSceneOverlays, true);
        FramePacer.OpenVR.OverlayFlag(_handle, FramePacer.OpenVR.OverlayFlagVisibleInDashboard, true);
        FramePacer.OpenVR.OverlaySortOrder(_handle, 150);
        FramePacer.OpenVR.OverlayRelativeTo(_handle, 0, new float[] { 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, -(float)Distance });
        return true;
    }

    public void Hide()
    {
        _lastSig = null;
        try { if (_handle != 0 && _shown && FramePacer.OpenVR.OverlayAvailable) FramePacer.OpenVR.OverlayHide(_handle); } catch { }
        _shown = false;
    }

    public void Dispose()
    {
        Hide();
        try { if (_handle != 0 && FramePacer.OpenVR.OverlayAvailable) FramePacer.OpenVR.OverlayDestroy(_handle); } catch { }
        _handle = 0;
        if (_held) { _held = false; VrLink.Release(); }
    }
}
