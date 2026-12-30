# PSVR2 Master Toolkit – All-in-One-Installation
# Installiert: App (mit eigener .NET-Laufzeit), PSVR2 Toolkit (Eigenbau-Treiber + offizielle CAPI-Dateien),
# Foveated-Modul, Toolkit-Einrichtungsprogramm (Blick-Kalibrierung), Verknuepfungen und Deinstallation.
# Vor jeder Aenderung an der PS VR2-App wird gesichert. Sonys Originaltreiber wird nie veraendert, nur umbenannt.
param(
    [string]$InstallRoot = (Join-Path $env:LOCALAPPDATA 'Programs\PSVR2-Master-Toolkit'),
    [string]$SteamBin = '',          # nur fuer Tests: anderer Ordner statt ...\PlayStation VR2 App\SteamVR_Plug-In\bin\win64
    [switch]$Unattended,             # nur fuer Tests: keine Rueckfragen
    [switch]$NoShortcuts             # nur fuer Tests
)
$ErrorActionPreference = 'Stop'
$Here = Split-Path -Parent $MyInvocation.MyCommand.Path
$SonyOrigHashes = @('AA0E1202420FE0014D8CC0634EFD02BA23F7C292EA9099D7BEFB09B4CCFD77E6')   # Sony-Treiber, fuer den der Eigenbau gebaut ist
$ToolkitFiles = @('libcrossipc.dll','libusb-1.0.dll','psvr2_toolkit_capi.dll','psvr2_toolkit_capi_loader.dll','psvr2_toolkit_capi_test.exe',
                  'psvr2_toolkit_legacy_ipc_server.exe','SDL3.dll','PSVR2Toolkit.VRCFT.dll','module.json')
try { $Host.UI.RawUI.WindowTitle = 'PSVR2 Master Toolkit – Installation' } catch {}

function Title($t) { Write-Host ''; Write-Host ('=' * 70) -ForegroundColor DarkCyan; Write-Host "  $t" -ForegroundColor Cyan; Write-Host ('=' * 70) -ForegroundColor DarkCyan }
function Step($n, $t, $why) { Write-Host ''; Write-Host "Schritt $n/7: $t" -ForegroundColor Yellow; if ($why) { Write-Host "  $why" -ForegroundColor Gray } }
function Ok($t) { Write-Host "  [OK] $t" -ForegroundColor Green }
function Info($t) { Write-Host "  $t" -ForegroundColor White }
function Warn($t) { Write-Host "  [!] $t" -ForegroundColor DarkYellow }
function Fail($t) { Write-Host "  [FEHLER] $t" -ForegroundColor Red }
function Ask($q) { if ($Unattended) { return $true }; Write-Host ''; $a = Read-Host "  $q [J/n]"; return ($a -eq '' -or $a -match '^[jJyY]') }
function Pause-Key($t) { if (-not $Unattended) { Write-Host ''; Read-Host "  $t (Enter)" | Out-Null } }
function Hash($f) { (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash }
function IsSony($f) { try { $s = Get-AuthenticodeSignature -LiteralPath $f; return ($s.SignerCertificate -and $s.SignerCertificate.Subject -match 'Sony Interactive Entertainment') } catch { return $false } }
function SteamVrRunning { return [bool](Get-Process vrserver, vrcompositor -ErrorAction SilentlyContinue) }

Title 'PSVR2 Master Toolkit  –  Installation'
Write-Host '  (c) 2026 PSVR2 Master Toolkit' -ForegroundColor DarkGray
Write-Host ''
Write-Host '  Dieses Programm richtet alles fuer die PS VR2 am PC ein:' -ForegroundColor White
Write-Host '   - App „PSVR2 Master Toolkit“ (Tests, Messung, erweiterte Einstellungen, Zentrieren, Kalibrierung)'
Write-Host '   - PSVR2 Toolkit: gemoddeter Treiber + offizielle Toolkit-/CAPI-Dateien (Eye-Tracking, besseres Tracking)'
Write-Host '   - Einrichtungsprogramm des Toolkits (Blick-Kalibrierung, Brillensitz)'
Write-Host '   - Foveated-Modul, Verknuepfungen, Deinstallation'
Write-Host ''
Write-Host '  Sicher: Sonys Originaltreiber bleibt erhalten, alles wird vorher gesichert und laesst sich'
Write-Host '  mit „Deinstallieren“ exakt zuruecksetzen. Es wird nichts aus dem Internet geladen.'
Write-Host "  Zielordner: $InstallRoot" -ForegroundColor Gray
if (-not (Ask 'Installation starten?')) { Write-Host '  Abgebrochen.'; exit 1 }

function Find-SteamPath {
    # Registry-Eintrag kann veraltet sein (Neuinstallation/Umzug von Steam): ersten Kandidaten nehmen, der existiert
    $k = Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue
    $c = @($k.SteamPath, $(if ($k.SteamExe) { Split-Path -Parent $k.SteamExe }),
           (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -ErrorAction SilentlyContinue).InstallPath,
           'C:\Program Files (x86)\Steam', 'C:\Program Files\Steam') |
         Where-Object { $_ } | ForEach-Object { ($_ -replace '/', '\').TrimEnd('\') }
    # kein Join-Path: wirft bei fehlendem Laufwerk
    foreach ($p in $c) { if ((Test-Path "$p\steam.exe") -or (Test-Path "$p\config")) { return $p } }
    return $null
}

# ------------------------------------------------------------------ 1. Pruefen
Step 1 'Voraussetzungen pruefen' 'Steam, SteamVR und die PlayStation VR2 App muessen installiert sein.'
if (-not $SteamBin) {
    $steam = Find-SteamPath
    if (-not $steam) { Fail 'Steam nicht gefunden. Bitte Steam installieren und erneut starten.'; Pause-Key 'Beenden'; exit 2 }
    # App und SteamVR koennen in einer zweiten Steam-Bibliothek liegen (libraryfolders.vdf)
    $libs = @($steam)
    $vdf = Join-Path $steam 'steamapps\libraryfolders.vdf'
    if (Test-Path -LiteralPath $vdf) { $libs += [regex]::Matches((Get-Content -LiteralPath $vdf -Raw -Encoding UTF8), '"path"\s+"([^"]+)"') | ForEach-Object { $_.Groups[1].Value.Replace('\\', '\') } }
    # [IO.Path]::Combine: Join-Path bricht bei einem nicht mehr vorhandenen Laufwerk ab
    function In-Library($rel) { $libs | ForEach-Object { [IO.Path]::Combine($_, "steamapps\common\$rel") } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1 }
    $app = 'PlayStation VR2 App\SteamVR_Plug-In\bin\win64'
    $SteamBin = In-Library $app
    if (-not $SteamBin) { $SteamBin = Join-Path $steam "steamapps\common\$app" }
    if (-not (In-Library 'SteamVR')) { Warn 'SteamVR scheint nicht installiert – bitte in Steam „SteamVR“ installieren.' } else { Ok 'SteamVR gefunden.' }
}
$drv = Join-Path $SteamBin 'driver_playstation_vr2.dll'
$orig = Join-Path $SteamBin 'driver_playstation_vr2_orig.dll'
$doDriver = $true
if (-not (Test-Path $drv)) {
    Fail 'PlayStation VR2 App nicht gefunden. In Steam die kostenlose „PlayStation VR2 App“ installieren, einmal starten, dann erneut installieren.'
    $doDriver = $false
} else {
    Ok 'PlayStation VR2 App gefunden.'
    # Welcher Sony-Treiber liegt vor?
    # Liegt Sonys Datei an Treiber-Stelle (frisch installiert oder von Steam zurueckgesetzt), ist sie die aktuelle Sony-Version
    if (IsSony $drv) { $sonyHash = Hash $drv }
    elseif (Test-Path $orig) { $sonyHash = Hash $orig }
    else { $sonyHash = $null }
    if (-not $sonyHash) {
        Fail 'Ein Toolkit-Treiber ist installiert, aber Sonys Original (driver_playstation_vr2_orig.dll) fehlt. In Steam bei der PlayStation VR2 App „Dateien ueberpruefen“, dann erneut installieren.'
        $doDriver = $false
    } elseif ($SonyOrigHashes -notcontains $sonyHash) {
        Warn 'Sony hat den PS VR2-Treiber aktualisiert. Der gemoddete Treiber passt dann nicht sicher.'
        Warn 'Der Treiber wird deshalb NICHT ersetzt – die App wird trotzdem installiert. Auf ein Toolkit-Update warten.'
        $doDriver = $false
    } else { Ok 'Sonys Treiber hat die passende Version fuer den gemoddeten Treiber.' }
}

# ------------------------------------------------------------------ 2. SteamVR beenden
$hands = Test-Path -LiteralPath (Join-Path $Here 'HandTracking-Einrichten.ps1')   # nur wenn das Paket Handtracking mitbringt
Step 2 'SteamVR beenden' 'Treiberdateien lassen sich nur tauschen, solange SteamVR aus ist.'
if (($doDriver -or $hands) -and (SteamVrRunning) -and -not $PSBoundParameters.ContainsKey('SteamBin')) {
    if (Ask 'SteamVR laeuft. Jetzt beenden? (ein laufendes Spiel wird geschlossen)') {
        Get-Process vrmonitor -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null }
        for ($i = 0; $i -lt 30 -and (SteamVrRunning); $i++) { Start-Sleep -Milliseconds 500 }
        Get-Process vrserver, vrcompositor, vrmonitor, vrdashboard, vrwebhelper, vrstartup -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
        Start-Sleep 2
        Ok 'SteamVR beendet.'
    } else { Warn 'SteamVR laeuft weiter – der Treiber wird nicht getauscht, nur die App installiert.'; $doDriver = $false; $hands = $false }
} else { Ok 'SteamVR ist aus (oder Treiber wird nicht getauscht).' }

# ------------------------------------------------------------------ 3. Dateien entpacken + Sicherung
Step 3 'Dateien vorbereiten und sichern' 'Die bisherigen Toolkit-/Treiberdateien werden gesichert, damit alles zurueckgesetzt werden kann.'
New-Item -ItemType Directory -Force $InstallRoot | Out-Null
$tmp = Join-Path $env:TEMP ('psvr2master_' + [guid]::NewGuid().ToString('N'))
Expand-Archive -LiteralPath (Join-Path $Here 'payload.zip') -DestinationPath $tmp -Force
Ok 'Installationsdateien entpackt.'
$stamp = Get-Date -Format 'yyyy-MM-dd_HH-mm-ss-fff'
$bk = Join-Path $InstallRoot "Backups\${stamp}_installation"
New-Item -ItemType Directory -Force $bk | Out-Null
$manifest = @{ Datum = (Get-Date).ToString('s'); SteamBin = $SteamBin; SteamPath = $steam; Vorher = @(); Neu = @() }
if ($doDriver) {
    foreach ($f in @('driver_playstation_vr2.dll','driver_playstation_vr2_orig.dll') + $ToolkitFiles) {
        $p = Join-Path $SteamBin $f
        if (Test-Path $p) { Copy-Item -LiteralPath $p -Destination $bk -Force; $manifest.Vorher += $f } else { $manifest.Neu += $f }
    }
    Ok "Sicherung angelegt: $bk"
}
# Manifest schon vor dem Tausch schreiben: auch nach einem Abbruch findet die Deinstallation die Sicherung
$manifest.Treiber = $doDriver
$manifest | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $bk 'installation.json')

# ------------------------------------------------------------------ 4. Toolkit
Step 4 'PSVR2 Toolkit installieren' 'Gemoddeter Treiber (mit erweiterten Einstellungen) + offizielle Toolkit-Dateien. Die CAPI bleibt die offizielle – volle Kompatibilitaet.'
if ($doDriver) {
    try {
        if (IsSony $drv) {
            # aktuelle Sony-Datei wird zum Original, das der Toolkit-Treiber laedt (alte _orig ist gesichert)
            Move-Item -LiteralPath $drv -Destination $orig -Force
            Ok 'Sonys Treiber als driver_playstation_vr2_orig.dll beiseitegelegt (wird vom Toolkit geladen).'
        } else { Ok 'Sonys Original ist bereits vorhanden.' }
        Copy-Item -LiteralPath (Join-Path $tmp 'Toolkit-Eigenbau\Treiber\driver_playstation_vr2.dll') -Destination $drv -Force
        foreach ($f in $ToolkitFiles) {
            $src = Join-Path $tmp "Toolkit-Eigenbau\Toolkit-Dateien\$f"
            if (Test-Path $src) { Copy-Item -LiteralPath $src -Destination (Join-Path $SteamBin $f) -Force }
        }
        Ok 'Gemoddeter Treiber und Toolkit-Dateien installiert.'
        $state = @{ EigenbauHash = (Hash $drv); OrigHash = (Hash $orig); Datum = (Get-Date).ToString('s') }
        New-Item -ItemType Directory -Force (Join-Path $InstallRoot 'Toolkit-Eigenbau') | Out-Null
        $state | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $InstallRoot 'Toolkit-Eigenbau\installiert.json')
    } catch {
        Fail "Toolkit konnte nicht installiert werden: $($_.Exception.Message)"
        Warn 'Stelle die Sicherung wieder her ...'
        foreach ($f in $manifest.Vorher) { Copy-Item -LiteralPath (Join-Path $bk $f) -Destination (Join-Path $SteamBin $f) -Force -ErrorAction SilentlyContinue }
        foreach ($f in $manifest.Neu) { Remove-Item -LiteralPath (Join-Path $SteamBin $f) -Force -ErrorAction SilentlyContinue }
        Warn 'Alter Zustand wiederhergestellt. Die App wird trotzdem installiert.'
        $doDriver = $false
    }
} else { Warn 'Toolkit-Treiber wird uebersprungen (siehe oben).' }
$manifest.Treiber = $doDriver
$manifest | ConvertTo-Json | Set-Content -Encoding UTF8 (Join-Path $bk 'installation.json')

# ------------------------------------------------------------------ 5. App
Step 5 'App installieren' 'PSVR2 Master Toolkit mit eigener .NET-Laufzeit (kein Download), Einrichtungsprogramm und Foveated-Modul.'
Get-Process PSVR2-Master-Toolkit, PSVR2-Tools -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$InstallRoot*" } | Stop-Process -Force -ErrorAction SilentlyContinue
foreach ($d in @('App','Werkzeuge')) {
    $src = Join-Path $tmp $d
    if (Test-Path $src) {
        $dst = Join-Path $InstallRoot $d
        if (Test-Path $dst) { Remove-Item -LiteralPath $dst -Recurse -Force }
        Copy-Item -LiteralPath $src -Destination $dst -Recurse -Force
    }
}
# Foveated-Modul Datei fuer Datei ersetzen: ein laufendes Spiel haelt die DLL fest, Einstellungen und Spielelisten bleiben
$fvTo = Join-Path $InstallRoot 'FoveatedModul\bin'
New-Item -ItemType Directory -Force $fvTo | Out-Null
foreach ($f in (Get-ChildItem -LiteralPath (Join-Path $tmp 'FoveatedModul\bin') -File)) {
    $t = Join-Path $fvTo $f.Name
    if ($f.Name -eq 'psvr2_foveated.ini' -and (Test-Path -LiteralPath $t)) { continue }
    try { Copy-Item -LiteralPath $f.FullName -Destination $t -Force } catch { Warn "Foveated-Datei $($f.Name) nicht ersetzbar (laeuft ein Spiel?): $($_.Exception.Message)" }
}
$eb = Join-Path $InstallRoot 'Toolkit-Eigenbau'
New-Item -ItemType Directory -Force $eb | Out-Null   # ohne Zielordner landete die DLL direkt darin statt in Treiber\
Copy-Item -LiteralPath (Join-Path $tmp 'Toolkit-Eigenbau\Treiber') -Destination $eb -Recurse -Force
Copy-Item -LiteralPath (Join-Path $tmp 'Toolkit-Eigenbau\LICENSE-PSVR2Toolkit.txt') -Destination $eb -Force
Set-Content -LiteralPath (Join-Path $InstallRoot 'PSVR2-Master-Toolkit.root') -Value 'Installationsordner von PSVR2 Master Toolkit' -Encoding UTF8
foreach ($f in @('Deinstallieren.ps1','Deinstallieren.cmd','LIESMICH.txt','LICENSE.txt')) { if (Test-Path (Join-Path $Here $f)) { Copy-Item -LiteralPath (Join-Path $Here $f) -Destination $InstallRoot -Force } }
# Mixed-Reality-Layer: Dateien aus der App nach MixedReality\bin legen und anmelden (Gegenstueck zu Deinstallieren.ps1).
# mr_region.ini bleibt unangetastet (ohne Datei und ohne allowed_apps zeichnet der Layer nichts). Fehlen die
# Layer-Dateien, wird nichts angemeldet, damit kein Wert auf eine fehlende Datei zeigt.
$mrFrom = Join-Path $InstallRoot 'App\MixedReality\bin'; $mrTo = Join-Path $InstallRoot 'MixedReality\bin'
foreach ($n in 'XR_APILAYER_mr_region.dll', 'XR_APILAYER_mr_region.json', 'openvr_api.dll') {
    $s = Join-Path $mrFrom $n; $t = Join-Path $mrTo $n
    if (-not (Test-Path -LiteralPath $s)) { continue }
    try {
        if (-not (Test-Path -LiteralPath $t) -or (Get-FileHash -LiteralPath $s).Hash -ne (Get-FileHash -LiteralPath $t).Hash) {
            New-Item -ItemType Directory -Force $mrTo | Out-Null
            Copy-Item -LiteralPath $s -Destination "$t.neu" -Force
            Move-Item -LiteralPath "$t.neu" -Destination $t -Force
        }
    } catch { Warn "Mixed-Reality-Datei $n nicht ersetzbar (laeuft ein Spiel?): $($_.Exception.Message)" }
}
$mrJson = Join-Path $mrTo 'XR_APILAYER_mr_region.json'
if ((Test-Path -LiteralPath $mrJson) -and (Test-Path -LiteralPath (Join-Path $mrTo 'XR_APILAYER_mr_region.dll'))) {
    $xrKey = [Microsoft.Win32.Registry]::CurrentUser.CreateSubKey('Software\Khronos\OpenXR\1\ApiLayers\Implicit')
    try { $xrKey.SetValue($mrJson, 0, [Microsoft.Win32.RegistryValueKind]::DWord); Ok 'Mixed-Reality-Layer angemeldet (greift nur in Spielen aus allowed_apps).' } finally { $xrKey.Close() }
} else { Warn 'Mixed-Reality-Layer-Dateien fehlen: nicht angemeldet.' }
$exe = Join-Path $InstallRoot 'App\PSVR2-Master-Toolkit.exe'
if (Test-Path $exe) { Ok "App installiert: $exe" } else { Fail 'App-Datei fehlt nach dem Kopieren.' }
if ($hands) {
    try {
        $reg = if ($PSBoundParameters.ContainsKey('SteamBin')) { '' } else { $steam }   # Testlauf: keinen Treiber anmelden
        & (Join-Path $Here 'HandTracking-Einrichten.ps1') -Target (Join-Path $InstallRoot 'HandTracking') -Source (Join-Path $tmp 'HandTracking') -SteamPath $reg
        Copy-Item -LiteralPath (Join-Path $Here 'HandTracking-Einrichten.ps1') -Destination $InstallRoot -Force
        Ok 'Handtracking eingerichtet (App: Experimentell > Hand & Finger).'
    } catch { Fail "Handtracking nicht eingerichtet: $($_.Exception.Message)" }
}
Remove-Item -LiteralPath $tmp -Recurse -Force -ErrorAction SilentlyContinue

# ------------------------------------------------------------------ 6. Verknuepfungen
Step 6 'Verknuepfungen anlegen' 'Desktop und Startmenue – und ein Eintrag zum Deinstallieren.'
if (-not $NoShortcuts) {
    $sh = New-Object -ComObject WScript.Shell
    $desk = [Environment]::GetFolderPath('Desktop')
    $menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'PSVR2 Master Toolkit'
    New-Item -ItemType Directory -Force $menu | Out-Null
    foreach ($target in @((Join-Path $desk 'PSVR2 Master Toolkit.lnk'), (Join-Path $menu 'PSVR2 Master Toolkit.lnk'))) {
        $l = $sh.CreateShortcut($target); $l.TargetPath = $exe; $l.WorkingDirectory = (Split-Path $exe); $l.IconLocation = "$exe,0"; $l.Description = 'PSVR2 Master Toolkit'; $l.Save()
    }
    $u = $sh.CreateShortcut((Join-Path $menu 'PSVR2 Master Toolkit deinstallieren.lnk')); $u.TargetPath = (Join-Path $InstallRoot 'Deinstallieren.cmd'); $u.WorkingDirectory = $InstallRoot; $u.Save()
    Ok 'Verknuepfungen auf dem Desktop und im Startmenue angelegt.'
} else { Ok 'Verknuepfungen uebersprungen (Test).' }

# ------------------------------------------------------------------ 7. Fertig
Step 7 'Fertig – erste Schritte' $null
Write-Host ''
Write-Host '  So geht es weiter:' -ForegroundColor Cyan
Write-Host '   1. SteamVR starten und die Brille aufsetzen.'
Write-Host '   2. „PSVR2 Master Toolkit“ oeffnen → Seite „Einrichtung“:'
Write-Host '        - „Raumkalibrierung starten“ (Spielbereich, einmalig)'
Write-Host '        - „Blick-Kalibrierung starten“ (Eye-Tracking, einmalig)'
Write-Host '   3. Seite „Headset-Test“: prueft die Brille komplett (ca. 4 Minuten).'
Write-Host '   4. Seite „Controller & Vibration“ (Umschalter „Erweitert“): Zitterfilter, Sticks, Trigger, Finger, Vibration nach Geschmack.'
Write-Host '   Tastenkuerzel im Spiel: Strg+Alt+Z zentrieren, Strg+Alt+Pfeile Hoehe/Drehung (alle in der App unter „Einrichtung“).'
if (-not $doDriver) { Write-Host ''; Warn 'Hinweis: Der Toolkit-Treiber wurde nicht installiert (Grund siehe oben). Die App zeigt den Stand unter „System“.' }
if (-not $Unattended -and -not $PSBoundParameters.ContainsKey('SteamBin')) {
    if (Ask 'PSVR2 Master Toolkit jetzt starten?') { Start-Process $exe }
    if ($doDriver -and (Ask 'SteamVR jetzt starten?')) { Start-Process 'steam://rungameid/250820' }
}
Write-Host ''
Ok 'Installation abgeschlossen.'
Pause-Key 'Fenster schliessen'
exit 0
