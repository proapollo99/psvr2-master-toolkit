using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using FramePacer.Core;

namespace FramePacer.App.Controls;

/// <summary>Anweisungstafel direkt in der Brille (SteamVR-Overlay): folgt dem Kopf, ca. 1,3 m vor den Augen,
/// leicht unterhalb der Blickmitte. Wird nur eingeblendet, solange ein Test die Brille braucht.</summary>
public sealed class HeadsetOverlay : IDisposable
{
    const int W = 1024, H = 560;                 // Layout-Groesse
    const double Scale = 0.625;                  // uebertragen werden 640x350 Pixel (ca. 0,9 MB statt 2,3 MB)
    const int PxW = (int)(W * Scale), PxH = (int)(H * Scale);
    const int MinIntervalMs = 300;               // hoechstens ~3 Bilder pro Sekunde an SteamVR (sonst ruckelt das Bild in der Brille)
    readonly System.Diagnostics.Stopwatch _since = System.Diagnostics.Stopwatch.StartNew();
    readonly System.Windows.Threading.DispatcherTimer _flush = new() { Interval = TimeSpan.FromMilliseconds(MinIntervalMs) };
    bool _dirty;
    string _lastSig;
    ulong _handle;
    bool _held, _shown;
    public string LastError { get; private set; }
    public int Pushes { get; private set; }

    readonly TextBlock _title = new() { FontSize = 46, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap };
    readonly TextBlock _text = new() { FontSize = 32, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
    readonly TextBlock _status = new() { FontSize = 30, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 14, 0, 0) };
    readonly ZoneMap _map = new() { Height = 230, Margin = new Thickness(0, 16, 0, 0) };
    readonly Border _root;

    public HeadsetOverlay()
    {
        var sp = new StackPanel();
        sp.Children.Add(_title); sp.Children.Add(_text); sp.Children.Add(_status); sp.Children.Add(_map);
        _root = new Border
        {
            Width = W, Height = H, Padding = new Thickness(36, 28, 36, 28), CornerRadius = new CornerRadius(28),
            Background = new SolidColorBrush(Color.FromArgb(235, 15, 17, 21)), BorderBrush = Ui.B("Accent"), BorderThickness = new Thickness(4),
            Child = sp,
        };
        TextElement.SetFontFamily(_root, new FontFamily("Segoe UI"));
        TextElement.SetForeground(_root, Ui.B("Text"));
        _flush.Tick += (_, _) => { if (_dirty) PushNow(); else _flush.Stop(); };
    }

    /// <summary>Zeigt bzw. aktualisiert die Tafel. map = Bereichsgrafik (Kamera-Test) oder null.</summary>
    public void Show(string title, string text, string status = null, Level statusLevel = Level.Info, CameraZoneTest.Progress map = null)
    {
        try
        {
            if (!Ensure()) return;
            _title.Text = title; _text.Text = text ?? "";
            _status.Text = status ?? ""; _status.Visibility = string.IsNullOrEmpty(status) ? Visibility.Collapsed : Visibility.Visible;
            _status.Foreground = statusLevel switch { Level.Ok => Ui.B("Ok"), Level.Warn => Ui.B("Warn"), Level.Bad => Ui.B("Bad"), _ => Ui.B("Text") };
            _map.Visibility = map == null ? Visibility.Collapsed : Visibility.Visible;
            if (map != null) _map.Show(map);
            // nur bei echter Aenderung neu uebertragen (Zahlen/Positionen grob gerundet)
            var sig = title + "|" + text + "|" + status + "|" + statusLevel + "|" + (map == null ? "" :
                $"{map.StepIdx}/{Math.Floor(map.Counted)}/{map.InZone}/" + string.Join(";", map.Controllers.Select(c => $"{Math.Round(c.Az / 3)},{Math.Round(c.El / 3)},{c.Tracked}")));
            if (sig == _lastSig && _shown) return;
            _lastSig = sig;
            _dirty = true;
            if (_since.ElapsedMilliseconds >= MinIntervalMs) PushNow(); else if (!_flush.IsEnabled) _flush.Start();
            if (!_shown) { OpenVR.OverlayShow(_handle); _shown = true; }
        }
        catch (Exception ex) { LastError = ex.Message; }
    }

    void PushNow()
    {
        try { Push(); Pushes++; } catch (Exception ex) { LastError = ex.Message; }
        _dirty = false; _since.Restart();
    }

    public void Hide()
    {
        _flush.Stop(); _dirty = false; _lastSig = null;
        try { if (_handle != 0 && _shown && OpenVR.OverlayAvailable) OpenVR.OverlayHide(_handle); } catch { }
        _shown = false;
    }

    bool Ensure()
    {
        if (_handle != 0 && OpenVR.OverlayAvailable) return true;
        if (!SteamVr.Running) { LastError = "SteamVR läuft nicht"; return false; }
        if (!_held) { if (!VrLink.Acquire(out var err)) { LastError = err; return false; } _held = true; }
        if (!OpenVR.OverlayAvailable) { LastError = "SteamVR bietet keine Einblendungen (IVROverlay_028)"; return false; }
        int e = OpenVR.OverlayCreate("psvr2tools.anleitung", "PSVR2 Master Toolkit Anleitung", out _handle);
        if (e != 0 || _handle == 0) { LastError = "Einblendung abgelehnt (Fehler " + e + ")"; _handle = 0; return false; }
        OpenVR.OverlayWidth(_handle, 0.95f);
        // Mit dem SteamVR-Menue/Desktop einsortieren und vorne halten (sonst verschwindet die Tafel dahinter)
        OpenVR.OverlayFlag(_handle, OpenVR.OverlayFlagSortWithNonSceneOverlays, true);
        OpenVR.OverlayFlag(_handle, OpenVR.OverlayFlagVisibleInDashboard, true);
        OpenVR.OverlaySortOrder(_handle, 200);
        // Zeilenweise 3x4-Matrix: keine Drehung, 1,3 m vor der Brille, 15 cm unter der Blickmitte
        OpenVR.OverlayRelativeTo(_handle, 0, new float[] { 1, 0, 0, 0, 0, 1, 0, -0.15f, 0, 0, 1, -1.3f });
        LastError = null;
        return true;
    }

    void Push()
    {
        _root.Measure(new Size(W, H)); _root.Arrange(new Rect(0, 0, W, H)); _root.UpdateLayout();
        var bmp = new RenderTargetBitmap(PxW, PxH, 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bmp.Render(_root);
        var px = new byte[PxW * PxH * 4];
        bmp.CopyPixels(px, PxW * 4, 0);
        // WPF liefert BGRA (vormultipliert), SteamVR erwartet RGBA
        for (int i = 0; i < px.Length; i += 4)
        {
            byte a = px[i + 3], b = px[i], r = px[i + 2];
            if (a > 0 && a < 255) { b = (byte)Math.Min(255, b * 255 / a); r = (byte)Math.Min(255, r * 255 / a); px[i + 1] = (byte)Math.Min(255, px[i + 1] * 255 / a); }
            px[i] = r; px[i + 2] = b;
        }
        var h = GCHandle.Alloc(px, GCHandleType.Pinned);
        try { int e = OpenVR.OverlayRaw(_handle, h.AddrOfPinnedObject(), PxW, PxH); if (e != 0) LastError = "Bild nicht übernommen (Fehler " + e + ")"; }
        finally { h.Free(); }
    }

    public void Dispose()
    {
        Hide();
        try { if (_handle != 0 && OpenVR.OverlayAvailable) OpenVR.OverlayDestroy(_handle); } catch { }
        _handle = 0;
        if (_held) { _held = false; VrLink.Release(); }
    }
}
