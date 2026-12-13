# Installiert den OpenXR-Layer "XR_APILAYER_mr_region" nur für den aktuellen Benutzer (kein Admin).
#   1. Dateien nach <Toolkit>\MixedReality\bin kopieren
#   2. Einstellungsdatei <Toolkit>\MixedReality\mr_region.ini anlegen, falls es sie nicht gibt
#   3. EINEN Registry-Wert eintragen:
#        HKCU\Software\Khronos\OpenXR\1\ApiLayers\Implicit
#        Name  = <Toolkit>\MixedReality\bin\XR_APILAYER_mr_region.json   Wert = 0 (DWORD)
# Rückgängig: Deinstallieren-MR-Layer.ps1. Nur Dateien, ohne Registry: -NurDateien
param(
    [string]$Quelle = (Join-Path $PSScriptRoot '..\build\layer\Release'),
    [string]$Toolkit = (Join-Path $env:LOCALAPPDATA 'Programs\PSVR2-Master-Toolkit'),
    [switch]$NurDateien
)
$ErrorActionPreference = 'Stop'
$dateien = 'XR_APILAYER_mr_region.dll', 'XR_APILAYER_mr_region.json', 'openvr_api.dll'
foreach ($d in $dateien) {
    if (-not (Test-Path -LiteralPath (Join-Path $Quelle $d))) { throw "Fehlt in ${Quelle}: $d (erst bauen: cmake --build mr-demo\build --config Release)" }
}
$mr = Join-Path $Toolkit 'MixedReality'
$bin = Join-Path $mr 'bin'
New-Item -ItemType Directory -Force -Path $bin | Out-Null
foreach ($d in $dateien) {
    # Erst neben das Ziel kopieren, dann ersetzen: nie eine halb geschriebene DLL im Zielordner.
    $tmp = Join-Path $bin ($d + '.neu')
    try {
        [IO.File]::Copy((Join-Path $Quelle $d), $tmp, $true)
        [IO.File]::Move($tmp, (Join-Path $bin $d), $true)
    }
    catch {
        Remove-Item -LiteralPath $tmp -Force -ErrorAction SilentlyContinue
        throw "$d ist in Benutzung (läuft ein VR-Spiel?). Spiel beenden und erneut starten. ($_)"
    }
}
$ini = Join-Path $mr 'mr_region.ini'
if (-not (Test-Path -LiteralPath $ini)) {
    [IO.File]::WriteAllText($ini, "schema_version = 1`r`nenabled = true`r`n# Der Layer zeichnet nur in diesen Programmen (Dateiname, mit ; getrennt). Leer = in keinem Spiel.`r`nallowed_apps =`r`nmode = window`r`n")
    Write-Host "Einstellungen angelegt: $ini"
}
$json = Join-Path $bin 'XR_APILAYER_mr_region.json'
if ($NurDateien) { Write-Host "Dateien kopiert nach $bin (nicht registriert)."; return }
# .NET-Registry statt New-ItemProperty: der Pfad im Namen darf Sonderzeichen (wie + oder [) enthalten.
$key = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Khronos\OpenXR\1\ApiLayers\Implicit')
try { $key.SetValue($json, 0, [Microsoft.Win32.RegistryValueKind]::DWord) } finally { $key.Close() }
Write-Host "Registriert (nur dieser Benutzer): $json"
Write-Host 'Abschalten ohne Deinstallation: enabled = false in mr_region.ini oder Umgebungsvariable DISABLE_XR_APILAYER_MR_REGION=1.'
