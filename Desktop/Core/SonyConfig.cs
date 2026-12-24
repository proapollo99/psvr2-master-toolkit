using System.IO;

namespace FramePacer.Core;

/// <summary>Sonys eigene Einstellungen der PS VR2-App (%LOCALAPPDATA%\Sony\PlayStation VR2\config.ini) –
/// dieselben Werte wie im Menü „PS VR2-Einstellungen“ in SteamVR. Wird mit gesichert.</summary>
public static class SonyConfig
{
    public static string File => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Sony", "PlayStation VR2", "config.ini");


}
