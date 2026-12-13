# Meldet den Layer ab und löscht seine Dateien in <Toolkit>\MixedReality\bin.
# Einstellungen und Protokoll bleiben, außer mit -Alles.
param(
    [string]$Toolkit = (Join-Path $env:LOCALAPPDATA 'Programs\PSVR2-Master-Toolkit'),
    [switch]$Alles
)
$ErrorActionPreference = 'Stop'
$mr = Join-Path $Toolkit 'MixedReality'
$bin = Join-Path $mr 'bin'
$json = Join-Path $bin 'XR_APILAYER_mr_region.json'
$key = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Khronos\OpenXR\1\ApiLayers\Implicit', $true)
if ($key) {
    try {
        if ($null -ne $key.GetValue($json)) { $key.DeleteValue($json); Write-Host 'Abgemeldet.' }
    } finally { $key.Close() }
}
# Nur eigene Dateien, nie den ganzen Ordner.
foreach ($d in 'XR_APILAYER_mr_region.dll', 'XR_APILAYER_mr_region.json', 'openvr_api.dll') {
    $p = Join-Path $bin $d
    if (Test-Path -LiteralPath $p) {
        try { Remove-Item -LiteralPath $p -Force } catch { Write-Warning "$d ist in Benutzung (läuft ein VR-Spiel?) und bleibt liegen: $_" }
    }
}
if ($Alles) {
    foreach ($d in 'mr_region.ini', 'mr_status.ini', 'mr_layer.log', 'mr_layer.log.old') {
        Remove-Item -LiteralPath (Join-Path $mr $d) -Force -ErrorAction SilentlyContinue
    }
}
Write-Host 'Fertig.'
