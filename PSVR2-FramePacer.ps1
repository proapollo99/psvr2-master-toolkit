#Requires -Version 7.0
<#
.SYNOPSIS
  PSVR2 Master Toolkit (Konsole) - sorgt fuer gleichmaessige Bildraten mit der PS VR2 am PC (SteamVR / OpenXR).

.DESCRIPTION
  Ersetzt NICHT SteamVR (Sonys PSVR2-Treiber laeuft nur dort), sondern stellt SteamVR und Windows
  auf "echte" Frames ein - ohne Zwischenbilder:
    * Motion Smoothing AUS (keine berechneten Zwischenbilder / Doppelbilder)
    * keine Bildraten-Drosselung (keine "halbe Rate")
    * native Render-Aufloesung (100 %) global und pro Spiel
    * Bildwiederholrate global (90 / 120 Hz) und optional pro Spiel
      (schwere Sims nativ 90 Hz, leichte Spiele nativ 120 Hz)
    * Windows-Bremsen: Xbox Game DVR, USB-Energiesparen, Spielmodus
    * Live-Messung mit echten Frame-Zeiten aus SteamVR (OpenVRBridge.cs) + NVIDIA-Treiberdaten
    * OPTIMAL: misst das laufende Spiel und stellt Hz/Aufloesung pro Spiel automatisch ein
    * Aenderungen gehen bei laufendem SteamVR live ueber die SteamVR-Schnittstelle
  Jede Aenderung wird vorher gesichert und laesst sich mit "Wiederherstellen" zuruecknehmen.

.EXAMPLE
  .\PSVR2-FramePacer.ps1                      # interaktives Menue
  .\PSVR2-FramePacer.ps1 -Aktion Analyse
  .\PSVR2-FramePacer.ps1 -Aktion Profil -Hz 120
  .\PSVR2-FramePacer.ps1 -Aktion Spiel -Spiel iracing -SpielHz 90
  .\PSVR2-FramePacer.ps1 -Aktion Windows
  .\PSVR2-FramePacer.ps1 -Aktion Wiederherstellen
#>
[CmdletBinding()]
param(
    [ValidateSet('Menue','Analyse','Profil','Spiel','Windows','Wiederherstellen','Messung','Aufloesung','Optimal','Laden')]
    [string]$Aktion = 'Menue',
    [ValidateSet(90,120)] [int]$Hz = 120,
    [string]$Spiel,
    [ValidateSet(0,90,120)] [int]$SpielHz = 0,
    [ValidateRange(30,200)] [int]$Aufloesung = 100,
    # Profil-Aufloesung: Display = ca. 1:1 zum Brillen-Display in der Bildmitte, Treiber = SteamVR 100 %
    [ValidateSet('Display','Treiber')] [string]$Basis = 'Display',
    # Linsen-Faktor pro Achse fuer "Display-nativ" (1.4 = gaengiger Wert fuer 1:1 in der Linsenmitte)
    [ValidateRange(1.0,2.0)] [double]$Linsenfaktor = 1.4,
    [ValidateRange(5,600)] [int]$MessSekunden = 60,
    [ValidateRange(0,60)] [int]$Vorlauf = 10,
    # Wie lange die Messung auf ein laufendes VR-Spiel wartet (Sekunden)
    [ValidateRange(0,1800)] [int]$WarteSpiel = 300,
    # Nur zum Testen: andere vrsettings-Datei bearbeiten statt der echten
    [string]$VrSettingsPfad
)

$ErrorActionPreference = 'Stop'
$Script:Root       = $PSScriptRoot
$Script:BackupDir  = Join-Path $Root 'Backups'
function Find-SteamPath {
    # Registry-Eintrag kann veraltet sein (Neuinstallation/Umzug von Steam): ersten Kandidaten nehmen, der existiert
    $k = Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue
    $c = @($k.SteamPath, $(if ($k.SteamExe) { Split-Path -Parent $k.SteamExe }),
           (Get-ItemProperty 'HKLM:\SOFTWARE\WOW6432Node\Valve\Steam' -ErrorAction SilentlyContinue).InstallPath,
           'C:\Program Files (x86)\Steam', 'C:\Program Files\Steam') |
         Where-Object { $_ } | ForEach-Object { ($_ -replace '/', '\').TrimEnd('\') }
    foreach ($p in $c) { if ((Test-Path (Join-Path $p 'steam.exe')) -or (Test-Path (Join-Path $p 'config'))) { return $p } }
    return $null
}
$Script:SteamPath  = Find-SteamPath
if (-not $SteamPath) { $Script:SteamPath = 'C:\Program Files (x86)\Steam' }
$Script:RealVrSettings = Join-Path $SteamPath 'config\steamvr.vrsettings'
$Script:VrSettings = if ($VrSettingsPfad) { $VrSettingsPfad } else { $RealVrSettings }

# SteamVR-Werte (aus dem SteamVR-Dashboard-Code ermittelt)
$SmoothingName = @{ 0 = 'global'; 1 = 'AN (erzwungen)'; 2 = 'AUS'; 3 = 'immer AN' }
$UsbGroup = '2a737441-1930-4402-8d77-b2bebba308a3'
$UsbSetting = '48e6b7a6-50f5-4782-a5d4-53bb8f07e226'

# ------------------------------------------------------------------ Hilfsfunktionen
function Write-Head($t) { Write-Host ""; Write-Host "== $t ==" -ForegroundColor Cyan }
function Write-Ok($t)   { Write-Host "  [OK]   $t" -ForegroundColor Green }
function Write-Warn2($t){ Write-Host "  [!]    $t" -ForegroundColor Yellow }
function Write-Bad($t)  { Write-Host "  [X]    $t" -ForegroundColor Red }
function Write-Info($t) { Write-Host "         $t" -ForegroundColor Gray }

function Test-SteamVRRunning {
    [bool](Get-Process -Name vrserver, vrmonitor, vrcompositor -ErrorAction SilentlyContinue)
}

function Assert-SteamVRClosed {
    if ($VrSettings -eq $RealVrSettings -and (Test-SteamVRRunning)) {
        throw "SteamVR laeuft gerade. Bitte SteamVR komplett beenden (sonst ueberschreibt es die Aenderungen beim Schliessen) und erneut starten."
    }
}

function Read-VrSettings {
    if (-not (Test-Path $VrSettings)) { throw "steamvr.vrsettings nicht gefunden: $VrSettings" }
    Get-Content $VrSettings -Raw | ConvertFrom-Json -AsHashtable
}

function Save-VrSettings($cfg) {
    $json = $cfg | ConvertTo-Json -Depth 20
    $null = $json | ConvertFrom-Json   # Gegenprobe: gueltiges JSON?
    Set-Content -Path $VrSettings -Value $json -Encoding utf8NoBOM
}

function New-Backup([string]$Grund) {
    $null = New-Item -ItemType Directory -Force $BackupDir
    $stamp = Get-Date -Format 'yyyy-MM-dd_HH-mm-ss-fff'
    $dir = Join-Path $BackupDir "$stamp`_$Grund"
    $null = New-Item -ItemType Directory -Force $dir
    if (Test-Path $VrSettings) { Copy-Item $VrSettings (Join-Path $dir 'steamvr.vrsettings') }
    Get-WindowsState | ConvertTo-Json | Set-Content (Join-Path $dir 'windows.json') -Encoding utf8NoBOM
    Write-Info "Backup angelegt: $dir"
    $dir
}

# ------------------------------------------------------------------ OpenVR-Verbindung (OpenVRBridge.cs)
$Script:OpenVRDll = Join-Path $SteamPath 'steamapps\common\SteamVR\bin\win64\openvr_api.dll'

function Connect-OpenVR {
    if (-not ('FramePacer.OpenVR' -as [type])) { Add-Type -Path (Join-Path $Root 'OpenVRBridge.cs') }
    if (-not (Test-Path $OpenVRDll)) { throw "openvr_api.dll nicht gefunden: $OpenVRDll" }
    if (-not [FramePacer.OpenVR]::Connect($OpenVRDll)) { throw "Keine Verbindung zu SteamVR: $([FramePacer.OpenVR]::LastError)" }
}
function Disconnect-OpenVR { if ('FramePacer.OpenVR' -as [type]) { [FramePacer.OpenVR]::Disconnect() } }

function ConvertTo-Cmp($v) { if ($null -eq $v) { '<null>' } else { $v | ConvertTo-Json -Compress -Depth 5 } }

# Gleichheit mit Toleranz fuer Kommazahlen (SteamVR speichert 0.68 als 0.6800000071...)
function Test-SameValue($a, $b) {
    if ($null -eq $a -or $null -eq $b) { return ($null -eq $a) -and ($null -eq $b) }
    if ($a -is [bool] -or $b -is [bool]) { return ($a -is [bool]) -and ($b -is [bool]) -and ($a -eq $b) }
    $da = 0.0; $db = 0.0
    if ([double]::TryParse("$a", [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$da) -and
        [double]::TryParse("$b", [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$db)) {
        return [math]::Abs($da - $db) -lt 1e-4
    }
    (ConvertTo-Cmp $a) -eq (ConvertTo-Cmp $b)
}

# Vergleicht zwei Config-Staende und liefert die geaenderten / entfernten Schluessel.
function Get-ConfigChanges($old, $new) {
    foreach ($sec in $new.Keys) {
        $ns = $new[$sec]; if ($ns -isnot [System.Collections.IDictionary]) { continue }
        $os = $old[$sec]; if ($os -isnot [System.Collections.IDictionary]) { $os = @{} }
        foreach ($k in $ns.Keys) {
            $nv = $ns[$k]
            if ($nv -is [System.Collections.IDictionary] -or $nv -is [array]) { continue }
            if (-not (Test-SameValue $os[$k] $nv)) { [pscustomobject]@{ Op = 'set'; Section = $sec; Key = $k; Value = $nv } }
        }
        foreach ($k in $os.Keys) { if (-not $ns.Contains($k)) { [pscustomobject]@{ Op = 'remove'; Section = $sec; Key = $k; Value = $null } } }
    }
}

function Set-LiveSetting($c) {
    $v = $c.Value
    $err = if ($c.Op -eq 'remove') { [FramePacer.OpenVR]::RemoveKey($c.Section, $c.Key) }
           elseif ($v -is [bool]) { [FramePacer.OpenVR]::SetBool($c.Section, $c.Key, $v) }
           elseif ($v -is [int] -or $v -is [long]) { [FramePacer.OpenVR]::SetInt($c.Section, $c.Key, [int]$v) }
           elseif ($v -is [double] -or $v -is [single] -or $v -is [decimal]) { [FramePacer.OpenVR]::SetFloat($c.Section, $c.Key, [single]$v) }
           else { Write-Warn2 "Typ von $($c.Section)/$($c.Key) nicht unterstuetzt - uebersprungen."; 0 }
    if ($err -ne 0) { throw "SteamVR lehnt $($c.Section)/$($c.Key) ab (Fehler $err)." }
}

# Aendert die SteamVR-Config: laeuft SteamVR, live ueber die SteamVR-Schnittstelle
# (kein Beenden noetig), sonst direkt in der Datei. Vorher immer Backup.
function Update-VrConfig([string]$Grund, [scriptblock]$Mutator) {
    $old = Read-VrSettings
    $new = Read-VrSettings
    $null = & $Mutator $new
    $changes = @(Get-ConfigChanges $old $new)
    if (-not $changes.Count) { Write-Info 'Bereits so eingestellt - keine Aenderung noetig.'; return }
    $null = New-Backup $Grund
    if ($VrSettings -eq $RealVrSettings -and (Test-SteamVRRunning)) {
        Connect-OpenVR
        try { foreach ($c in $changes) { Set-LiveSetting $c } } finally { Disconnect-OpenVR }
        # SteamVR schreibt die Datei kurz verzoegert - warten, bis alle Aenderungen drinstehen
        $deadline = (Get-Date).AddSeconds(5); $synced = $false
        while (-not $synced -and (Get-Date) -lt $deadline) {
            Start-Sleep -Milliseconds 200
            try {
                $now = Read-VrSettings
                $synced = -not @($changes | Where-Object {
                    $sec = $now[$_.Section]
                    if ($_.Op -eq 'remove') { $sec -is [System.Collections.IDictionary] -and $sec.Contains($_.Key) }
                    else { $sec -isnot [System.Collections.IDictionary] -or -not (Test-SameValue $sec[$_.Key] $_.Value) }
                }).Count
            } catch { }
        }
        Write-Info "$($changes.Count) Einstellung(en) live an SteamVR uebergeben (SteamVR musste nicht beendet werden)."
        if (-not $synced) { Write-Warn2 'SteamVR hat die Aenderung noch nicht in die Datei geschrieben - Anzeige kann kurz veraltet sein.' }
    } else {
        Save-VrSettings $new
    }
}

function Get-RegValue($path, $name) {
    try { (Get-ItemProperty -Path $path -Name $name -ErrorAction Stop).$name } catch { $null }
}

function Get-UsbSuspendAc {
    $out = powercfg /q SCHEME_CURRENT $UsbGroup $UsbSetting 2>$null
    $line = $out | Where-Object { $_ -match '(Wechselstrom|AC Power).*0x' } | Select-Object -First 1
    if ($line -match '0x([0-9a-fA-F]+)') { [Convert]::ToInt32($Matches[1], 16) } else { $null }
}

function Get-WindowsState {
    [ordered]@{
        GameDVR_Enabled     = Get-RegValue 'HKCU:\System\GameConfigStore' 'GameDVR_Enabled'
        AppCaptureEnabled   = Get-RegValue 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' 'AppCaptureEnabled'
        AutoGameModeEnabled = Get-RegValue 'HKCU:\Software\Microsoft\GameBar' 'AutoGameModeEnabled'
        UsbSuspendAc        = Get-UsbSuspendAc
    }
}

function Get-SteamAppNames {
    $names = @{}
    $libs = [System.Collections.Generic.List[string]]::new()
    $libs.Add((Join-Path $SteamPath 'steamapps'))
    foreach ($vdf in @((Join-Path $SteamPath 'steamapps\libraryfolders.vdf'), (Join-Path $SteamPath 'config\libraryfolders.vdf'))) {
        if (Test-Path $vdf) {
            foreach ($m in [regex]::Matches((Get-Content $vdf -Raw), '"path"\s+"([^"]+)"')) {
                $libs.Add((Join-Path ($m.Groups[1].Value -replace '\\\\', '\') 'steamapps'))
            }
        }
    }
    foreach ($lib in ($libs | Select-Object -Unique)) {
        Get-ChildItem $lib -Filter 'appmanifest_*.acf' -ErrorAction SilentlyContinue | ForEach-Object {
            $txt = Get-Content $_.FullName -Raw
            if ($txt -match '"appid"\s+"(\d+)"' ) { $id = $Matches[1]
                if ($txt -match '"name"\s+"([^"]+)"') { $names[$id] = $Matches[1] } }
        }
    }
    $names
}

function Get-GameSections($cfg) {
    $appNames = Get-SteamAppNames
    $list = foreach ($key in $cfg.Keys) {
        if ($key -notmatch '^(steam\.app\.|system\.generated\.)') { continue }
        $s = $cfg[$key]
        if ($s -isnot [System.Collections.IDictionary]) { continue }
        $name = $key
        if ($key -match '^steam\.app\.(\d+)$') {
            $name = if ($appNames[$Matches[1]]) { $appNames[$Matches[1]] } else { "Steam-App $($Matches[1]) (nicht installiert)" }
        } elseif ($key -match '^system\.generated\.(?:openxr\.)?(.+?)(?:\.exe)?$') {
            $name = $Matches[1]
        }
        [pscustomobject]@{
            Key        = $key
            Name       = $name
            Smoothing  = $s['motionSmoothingOverride']
            Throttle   = $s['framesToThrottle']
            Resolution = $s['resolutionScale']
            Hz         = $s['preferredRefreshRate']
        }
    }
    $list | Sort-Object Name
}

# ------------------------------------------------------------------ Aufloesung (Display-nativ)
# SteamVR-Skala ist flaechenbasiert: Breite = Treiberbreite * sqrt(Skala).
# Effektive Aufloesung eines Spiels = global * Spiel-Wert.
function Get-HmdInfo {
    # Standardwerte PSVR2 (aus vrcompositor-Log ermittelt), falls Log fehlt
    $info = [ordered]@{ PanelW = 2000; PanelH = 2040; RecW = 3400; RecH = 3468; Hz = 120.0; Hidden = 0.2214; Quelle = 'PSVR2-Standardwerte' }
    $logs = @('vrcompositor.txt', 'vrcompositor.previous.txt') | ForEach-Object { Join-Path $SteamPath "logs\$_" } | Where-Object { Test-Path $_ }
    foreach ($log in $logs) {
        $txt = Get-Content $log -Raw -ErrorAction SilentlyContinue
        $sel = [regex]::Matches($txt, 'Selected: width=(\d+) height=(\d+) refresh=(\d+)/(\d+)')
        $rec = [regex]::Matches($txt, 'HMD driver recommended: (\d+)x(\d+)[^\r\n]*?HiddenArea\(([\d.]+)%\)')
        if ($sel.Count -and $rec.Count) {
            $s = $sel[$sel.Count - 1]; $r = $rec[$rec.Count - 1]
            $info.PanelW = [int]$s.Groups[1].Value / 2       # zwei Augen nebeneinander
            $info.PanelH = [int]$s.Groups[2].Value
            $info.Hz     = [double]$s.Groups[3].Value / [double]$s.Groups[4].Value
            $info.RecW   = [int]$r.Groups[1].Value
            $info.RecH   = [int]$r.Groups[2].Value
            $info.Hidden = [double]$r.Groups[3].Value / 100
            $info.Quelle = Split-Path $log -Leaf
            break
        }
    }
    [pscustomobject]$info
}

function Get-DisplayNativePct($hmd) {
    [int][math]::Round([math]::Pow(($hmd.PanelW * $Linsenfaktor) / $hmd.RecW, 2) * 100)
}

function Get-EyeRes($hmd, [double]$scale) {
    $f = [math]::Sqrt($scale)
    "{0}x{1}" -f [int]($hmd.RecW * $f), [int]($hmd.RecH * $f)
}

function Get-GlobalScale($sv) {
    if ($sv['supersampleManualOverride'] -and $null -ne $sv['supersampleScale']) { [double]$sv['supersampleScale'] } else { $null }
}

# ------------------------------------------------------------------ Analyse
function Invoke-Analyse {
    Write-Head 'Hardware'
    $cpu = (Get-CimInstance Win32_Processor | Select-Object -First 1).Name.Trim()
    $gpu = Get-CimInstance Win32_VideoController | Where-Object Name -notmatch 'Basic|Virtual|Remote' | Select-Object -First 1
    $ram = [math]::Round((Get-CimInstance Win32_ComputerSystem).TotalPhysicalMemory / 1GB)
    Write-Info "CPU: $cpu"
    Write-Info "GPU: $($gpu.Name)  (Treiber $($gpu.DriverVersion))"
    Write-Info "RAM: $ram GB   Monitor: $($gpu.CurrentRefreshRate) Hz"

    Write-Head 'SteamVR (global)'
    if (Test-SteamVRRunning) { Write-Warn2 'SteamVR laeuft - zum AENDERN bitte vorher beenden.' }
    $cfg = Read-VrSettings
    $sv = $cfg['steamvr'] ?? @{}
    $hz = $sv['preferredRefreshRate']
    $budget = if ($hz) { [math]::Round(1000 / $hz, 1) } else { $null }
    Write-Info "Bildwiederholrate: $(if($hz){"$hz Hz  -> Frame-Budget $budget ms"}else{'Standard'})"
    if ($sv['motionSmoothing'] -eq $false) { Write-Ok 'Motion Smoothing global AUS (keine Zwischenbilder).' }
    else { Write-Bad 'Motion Smoothing global AN -> berechnete Zwischenbilder / Doppelbilder moeglich.' }
    $hmd = Get-HmdInfo
    $nat = Get-DisplayNativePct $hmd
    $gs  = Get-GlobalScale $sv
    Write-Head 'Aufloesung'
    Write-Info ("Brillen-Display pro Auge:      {0}x{1} @ {2:N2} Hz   (Quelle: {3})" -f $hmd.PanelW, $hmd.PanelH, $hmd.Hz, $hmd.Quelle)
    Write-Info ("SteamVR 100 % (Treiber) pro Auge: {0}x{1} = {2:N1}x so viele Pixel wie das Display" -f $hmd.RecW, $hmd.RecH, (($hmd.RecW * $hmd.RecH) / ($hmd.PanelW * $hmd.PanelH)))
    Write-Info ("Display-nativ (1:1 in der Bildmitte, Linsenfaktor {0}): ca. {1} %  = {2} pro Auge" -f $Linsenfaktor, $nat, (Get-EyeRes $hmd ($nat / 100)))
    if ($null -eq $gs) {
        Write-Warn2 'Globale Aufloesung "automatisch" - SteamVR waehlt selbst (bei dir bis 150 %).'
    } else {
        $pct = [int][math]::Round($gs * 100)
        $mps = [math]::Round($hmd.RecW * $hmd.RecH * $gs * 2 * (1 - $hmd.Hidden) * ($hz ?? 90) / 1e6)
        $msg = "Global eingestellt: $pct % = $(Get-EyeRes $hmd $gs) pro Auge, ca. $mps Mio. Pixel/s"
        if ($pct -gt $nat + 5) { Write-Warn2 "$msg - deutlich ueber Display-nativ, kostet viel GPU-Zeit." }
        elseif ($pct -lt $nat - 10) { Write-Warn2 "$msg - unter Display-nativ, Bild wird unschaerfer." }
        else { Write-Ok "$msg - Display-nativ." }
    }
    Write-Head 'SteamVR (weitere)'
    Write-Info "Bildrate pro Spiel erlaubt: $(if($sv['enablePerAppFPS']){'ja'}else{'nein'})"
    $tk = Join-Path $SteamPath 'steamapps\common\PlayStation VR2 App\SteamVR_Plug-In\bin\win64\psvr2_toolkit_capi.dll'
    if (Test-Path $tk) { Write-Info 'PSVR2 Toolkit (Community-Mod) im PSVR2-Treiber erkannt.' }
    if ($cfg['power'] -and $cfg['power']['overrideWindowsPowerScheme']) { Write-Ok 'SteamVR schaltet Windows auf Hoechstleistung.' }
    $osm = $cfg['openxr']; if ($osm -and $osm['metaUnityPluginCompatibility']) { Write-Info 'OpenXR: Meta-Unity-Kompatibilitaet aktiv.' }
    $drivers = Get-Content (Join-Path $env:LOCALAPPDATA 'openvr\openvrpaths.vrpath') -Raw -ErrorAction SilentlyContinue | ConvertFrom-Json
    $extra = $drivers.external_drivers | Where-Object { $_ -notmatch 'PlayStation VR2' }
    foreach ($d in $extra) { Write-Warn2 "Zusaetzlicher SteamVR-Treiber registriert: $d (unnoetig fuer PSVR2, kann Startzeit/Stabilitaet kosten)" }

    Write-Head 'Spiele-Einstellungen'
    $games = Get-GameSections $cfg
    $fmt = '{0,-38} {1,-16} {2,-11} {3,-11} {4}'
    Write-Host ($fmt -f 'Spiel', 'Motion Smoothing', 'Drosselung', 'Aufl. x glob', 'Hz') -ForegroundColor DarkCyan
    $problems = 0
    foreach ($g in $games) {
        $sm = if ($null -ne $g.Smoothing) { $SmoothingName[[int]$g.Smoothing] } else { 'global' }
        $th = switch ($g.Throttle) { $null {'keine'} 0 {'keine'} 1 {'HALBE RATE'} default {"1/$($_+1)"} }
        $res = if ($g.Resolution) { "$($g.Resolution) %" } else { '100 %' }
        $ghz = if ($g.Hz) { "$($g.Hz)" } else { 'global' }
        $bad = ($g.Smoothing -in 1, 3) -or ($g.Throttle -gt 0) -or ($g.Resolution -and $g.Resolution -ne 100)
        if ($bad) { $problems++ }
        $n = if ($g.Name.Length -gt 37) { $g.Name.Substring(0,36) + '~' } else { $g.Name }
        Write-Host ($fmt -f $n, $sm, $th, $res, $ghz) -ForegroundColor ($(if ($bad) { 'Yellow' } else { 'Gray' }))
    }
    if ($problems) { Write-Warn2 "$problems Spiele abweichend (gelb): Zwischenbilder, halbe Rate oder eigene Aufloesung (!= 100 % der globalen)." }
    else { Write-Ok 'Alle Spiele nativ.' }

    Write-Head 'Windows'
    $w = Get-WindowsState
    if ($w.GameDVR_Enabled -ne 0) { Write-Bad 'Xbox Game DVR (Hintergrundaufnahme) aktiv - kostet GPU-Zeit und erzeugt Ruckler.' } else { Write-Ok 'Game DVR aus.' }
    if ($w.AutoGameModeEnabled -eq 0) { Write-Warn2 'Windows-Spielmodus aus.' } else { Write-Ok 'Windows-Spielmodus an (Standard).' }
    if ($w.UsbSuspendAc -eq 1) { Write-Bad 'USB-Energiesparen (selektives Aussetzen) an - kann PSVR2-Adapter/Tracking kurz stocken lassen.' } else { Write-Ok 'USB-Energiesparen aus.' }
    $hags = Get-RegValue 'HKLM:\SYSTEM\CurrentControlSet\Control\GraphicsDrivers' 'HwSchMode'
    Write-Info "Hardware-beschleunigte GPU-Planung (HAGS): $(if($hags -eq 2){'an'}else{'aus'})  -> nur testweise aendern (Windows-Einstellungen > Grafik), Effekt je Spiel unterschiedlich."
    $hvci = Get-RegValue 'HKLM:\SYSTEM\CurrentControlSet\Control\DeviceGuard\Scenarios\HypervisorEnforcedCodeIntegrity' 'Enabled'
    if ($hvci -eq 1) { Write-Info 'Speicher-Integritaet (Kernisolierung) an: Sicherheitsfunktion, kostet wenige % CPU. Dieses Tool aendert sie bewusst NICHT.' }

    Write-Head 'Empfehlung'
    Write-Info 'Ohne Zwischenbilder muss JEDES Frame rechtzeitig fertig sein: 120 Hz = 8,3 ms, 90 Hz = 11,1 ms.'
    Write-Info 'Verpasst die GPU das Budget, zeigt SteamVR das alte Bild verschoben (Reprojektion) -> Doppelbilder.'
    Write-Info '1) Profil "Nativ" anwenden (Menue 2/3): Display-native Aufloesung, keine Drosselung, Motion Smoothing aus.'
    Write-Info '2) Pro Spiel die Hz waehlen (Menue 4): schwere Sims 90 Hz, leichte Spiele 120 Hz.'
    Write-Info '3) Reicht es trotzdem nicht: IM SPIEL Details senken bzw. DLSS "Qualitaet" nutzen - nicht die VR-Aufloesung.'
    Write-Info '4) Kontrolle: SteamVR > Einstellungen > Video > Frame-Timing; GPU-Zeit soll mit Reserve unter dem Budget liegen.'
}

# ------------------------------------------------------------------ NVIDIA-Treiberdaten (nvidia-smi)
$Script:NvFields = 'utilization.gpu,memory.used,memory.total,temperature.gpu,power.draw,power.limit,clocks.gr,clocks.max.gr,pcie.link.gen.current,pcie.link.gen.max,pcie.link.width.current,pcie.link.width.max,clocks_event_reasons.sw_power_cap,clocks_event_reasons.hw_slowdown,clocks_event_reasons.sw_thermal_slowdown,clocks_event_reasons.hw_thermal_slowdown,clocks_event_reasons.hw_power_brake_slowdown,pstate'

function Get-NvSample {
    $smi = Get-Command nvidia-smi -ErrorAction SilentlyContinue
    if (-not $smi) { return $null }
    $line = & $smi.Source "--query-gpu=$NvFields" --format=csv,noheader,nounits 2>$null | Select-Object -First 1
    if (-not $line) { return $null }
    $v = $line -split ',\s*'
    $num = { param($x) $d = 0.0; if ([double]::TryParse($x, [Globalization.NumberStyles]::Float, [Globalization.CultureInfo]::InvariantCulture, [ref]$d)) { $d } else { $null } }
    [pscustomobject]@{
        Util = & $num $v[0]; VramUsed = & $num $v[1]; VramTotal = & $num $v[2]; Temp = & $num $v[3]
        Power = & $num $v[4]; PowerLimit = & $num $v[5]; Clock = & $num $v[6]; ClockMax = & $num $v[7]
        PcieGen = & $num $v[8]; PcieGenMax = & $num $v[9]; PcieWidth = & $num $v[10]; PcieWidthMax = & $num $v[11]
        PowerCap = $v[12] -eq 'Active'; HwSlow = $v[13] -eq 'Active'
        Thermal = ($v[14] -eq 'Active') -or ($v[15] -eq 'Active'); PowerBrake = $v[16] -eq 'Active'
        PState = $v[17]
    }
}

function Get-NvSummary($samples) {
    $s = @($samples | Where-Object { $_ })
    if (-not $s.Count) { return $null }
    $n = $s.Count
    [pscustomobject]@{
        UtilAvg      = [math]::Round(($s | Measure-Object Util -Average).Average)
        ClockAvg     = [math]::Round(($s | Measure-Object Clock -Average).Average)
        ClockMax     = $s[0].ClockMax
        TempMax      = ($s | Measure-Object Temp -Maximum).Maximum
        PowerMax     = [math]::Round(($s | Measure-Object Power -Maximum).Maximum)
        PowerLimit   = $s[0].PowerLimit
        VramMax      = ($s | Measure-Object VramUsed -Maximum).Maximum
        VramTotal    = $s[0].VramTotal
        PowerCapPct  = [math]::Round(100 * @($s | Where-Object PowerCap).Count / $n)
        ThermalPct   = [math]::Round(100 * @($s | Where-Object { $_.Thermal -or $_.HwSlow -or $_.PowerBrake }).Count / $n)
        PcieOk       = ($s[0].PcieGen -ge $s[0].PcieGenMax) -and ($s[0].PcieWidth -ge $s[0].PcieWidthMax)
        Pcie         = "Gen$($s[0].PcieGen) x$($s[0].PcieWidth) (max Gen$($s[0].PcieGenMax) x$($s[0].PcieWidthMax))"
    }
}

function Write-NvSummary($nv) {
    if (-not $nv) { Write-Info 'NVIDIA-Daten nicht verfuegbar (nvidia-smi fehlt).'; return }
    Write-Info ("GPU-Last {0} %, Takt {1}/{2} MHz, max {3} degC, Strom max {4}/{5} W, VRAM max {6}/{7} MB, PCIe {8}" -f `
        $nv.UtilAvg, $nv.ClockAvg, $nv.ClockMax, $nv.TempMax, $nv.PowerMax, $nv.PowerLimit, $nv.VramMax, $nv.VramTotal, $nv.Pcie)
    if ($nv.ThermalPct -ge 5) { Write-Bad "Thermische/Hardware-Drosselung in $($nv.ThermalPct) % der Messung - Kuehlung/Luftstrom pruefen." }
    if ($nv.PowerCapPct -ge 30) { Write-Warn2 "Strom-Limit in $($nv.PowerCapPct) % der Messung erreicht - GPU laeuft am Anschlag (normal bei Volllast)." }
    if ($nv.VramTotal -and $nv.VramMax -ge 0.92 * $nv.VramTotal) { Write-Bad 'Grafikspeicher (VRAM) fast voll - fuehrt zu Nachlade-Rucklern. Texturqualitaet im Spiel senken.' }
    if (-not $nv.PcieOk) { Write-Warn2 "PCIe laeuft nicht mit voller Bandbreite: $($nv.Pcie) - Steckplatz/BIOS pruefen." }
}

# ------------------------------------------------------------------ Live-Messung (GPU/CPU-Engpass)
function Get-GpuByProcess {
    $rows = Get-CimInstance Win32_PerfFormattedData_GPUPerformanceCounters_GPUEngine -ErrorAction Stop
    $h = @{}
    foreach ($r in $rows) {
        if ($r.UtilizationPercentage -le 0 -or $r.Name -notmatch 'pid_(\d+)_.*engtype_3D') { continue }
        $h[[int]$Matches[1]] = ($h[[int]$Matches[1]] ?? 0) + $r.UtilizationPercentage
    }
    $h
}

function Get-Pctl([double[]]$v, [double]$p) {
    if (-not $v -or -not $v.Count) { return 0 }
    $s = [double[]]($v | Sort-Object)
    [math]::Round($s[[math]::Min($s.Count - 1, [int][math]::Floor($p * ($s.Count - 1)))], 2)
}

# Misst ein laufendes VR-Spiel: echte Frame-Zeiten (SteamVR), Reprojektions-Gruende,
# NVIDIA-Treiberdaten, CPU-Kerne und GPU-Nutzer. Ergebnis wird in Messungen\ gespeichert.
function Invoke-Messung([int]$Sekunden = 60) {
    Write-Head "Live-Messung ($Sekunden s)"
    $ovr = $false; $scenePid = 0; $appKey = $null; $procName = $null
    try { Connect-OpenVR; $ovr = $true } catch { Write-Warn2 "Frame-Zeiten nicht verfuegbar: $($_.Exception.Message) - messe nur Auslastung." }
    try {
        if ($ovr) {
            Write-Info 'Warte auf ein laufendes VR-Spiel (Spiel starten; Abbruch mit Strg+C) ...'
            $wait = (Get-Date).AddSeconds($WarteSpiel)
            do {
                $scenePid = [FramePacer.OpenVR]::SceneProcessId()
                if ($scenePid -ne 0 -and -not [FramePacer.OpenVR]::SceneLoading()) { break }
                Start-Sleep 1
            } while ((Get-Date) -lt $wait)
            if ($scenePid -ne 0) {
                $appKey = [FramePacer.OpenVR]::AppKeyByPid($scenePid)
                $procName = (Get-Process -Id $scenePid -ErrorAction SilentlyContinue).Name
                Write-Ok "Spiel erkannt: $procName  (SteamVR-Schluessel: $appKey)"
            } else { Write-Warn2 'Kein VR-Spiel erkannt - messe trotzdem (nur SteamVR-Umgebung).' }
        }
        Write-Info "Messung startet in $Vorlauf s - Brille aufsetzen und normal spielen (wie im Rennen / Level)."
        Start-Sleep $Vorlauf

        $frames = @{}; $gpuSum = @{}; $samples = 0; $cpuMaxCore = @(); $cpuAvg = @(); $nvs = @(); $loadingTicks = 0
        $end = (Get-Date).AddSeconds($Sekunden)
        # Langsame Abfragen (GPU je Prozess, CPU-Kerne, nvidia-smi: ~0,9 s) laufen parallel in einem
        # eigenen Thread, damit die Frame-Abfrage (SteamVR haelt nur ~1 s Verlauf) keine Luecken hat.
        $defs = "function Get-GpuByProcess { ${function:Get-GpuByProcess} }`nfunction Get-NvSample { ${function:Get-NvSample} }"
        $job = Start-ThreadJob -ArgumentList $defs, $NvFields, $end -ScriptBlock {
            param($defs, $NvFields, $end)
            . ([scriptblock]::Create($defs))
            while ((Get-Date) -lt $end) {
                $cores = Get-CimInstance Win32_PerfFormattedData_PerfOS_Processor | Where-Object Name -ne '_Total'
                [pscustomobject]@{
                    Gpu    = Get-GpuByProcess
                    CpuMax = ($cores | Measure-Object PercentProcessorTime -Maximum).Maximum
                    CpuAvg = ($cores | Measure-Object PercentProcessorTime -Average).Average
                    Nv     = Get-NvSample
                }
                Start-Sleep -Milliseconds 700
            }
        }
        $cs0 = if ($ovr) { [FramePacer.OpenVR]::GetCumulativeStats() }
        $sw = [Diagnostics.Stopwatch]::StartNew(); $gaps = 0; $lastIdx = 0; $spielEnde = $false
        while ((Get-Date) -lt $end) {
            if ($ovr -and $scenePid -and [FramePacer.OpenVR]::SceneProcessId() -ne $scenePid) {
                $spielEnde = $true; break    # Spiel beendet/gewechselt - nur die Zeit davor auswerten
            }
            if ($ovr) {
                if ([FramePacer.OpenVR]::SceneLoading()) { $loadingTicks++ }
                else {
                    $batch = [FramePacer.OpenVR]::GetFrameTimings(128)
                    if ($lastIdx -and $batch.Count -and $batch[0].FrameIndex -gt $lastIdx + 1) { $gaps++ }
                    foreach ($f in $batch) { if ($f.FrameIndex -and -not $frames.ContainsKey($f.FrameIndex)) { $frames[$f.FrameIndex] = $f } }
                    if ($batch.Count) { $lastIdx = $batch[-1].FrameIndex }
                }
            }
            Start-Sleep -Milliseconds 250
        }
        $elapsed = $sw.Elapsed.TotalSeconds
        $cs1 = if ($ovr) { [FramePacer.OpenVR]::GetCumulativeStats() }
        $jobData = if ($spielEnde) { Stop-Job $job; @(Receive-Job $job); Remove-Job $job -Force } else { @(Receive-Job $job -Wait -AutoRemoveJob) }
        foreach ($s in $jobData) {
            foreach ($k in $s.Gpu.Keys) { $gpuSum[$k] = ($gpuSum[$k] ?? 0) + $s.Gpu[$k] }
            $cpuMaxCore += $s.CpuMax; $cpuAvg += $s.CpuAvg; if ($s.Nv) { $nvs += $s.Nv }; $samples++
        }
    } finally { Disconnect-OpenVR }

    # ---- Auswertung Frame-Zeiten
    $ft = @($frames.Values | Sort-Object FrameIndex)
    $m = [ordered]@{
        Zeit = (Get-Date).ToString('s'); AppKey = $appKey; Prozess = $procName; Sekunden = $Sekunden
        Frames = $ft.Count; DisplayHz = 0; AppFps = 0; Budget = 0
        MissRate = 0; CpuMiss = 0; GpuMiss = 0; Dropped = 0; MotionFrames = 0
        GpuP50 = 0; GpuP95 = 0; GpuP99 = 0; CompGpuAvg = 0; AppCpuAvg = 0; AppGpuAvg = 0
        Limit = 'unbekannt'
    }
    if ($ft.Count -ge 30) {
        $dur = $ft[-1].SystemTimeInSeconds - $ft[0].SystemTimeInSeconds
        $presents = ($ft | Measure-Object NumFramePresents -Sum).Sum
        if ($dur -gt 0) { $m.DisplayHz = [math]::Round($presents / $dur, 1); $m.AppFps = [math]::Round(($ft.Count - 1) / $dur, 1) }
        $hzNom = if ($m.DisplayHz -ge 105) { 120 } elseif ($m.DisplayHz -ge 80) { 90 } else { [math]::Max(60, [math]::Round($m.DisplayHz)) }
        $m.Budget = [math]::Round(1000 / $hzNom, 2)
        $miss = @($ft | Where-Object { ($_.ReprojectionFlags -band 3) -ne 0 -or $_.NumFramePresents -gt 1 })
        $m.MissRate     = [math]::Round(100 * $miss.Count / $ft.Count, 2)
        $m.CpuMiss      = @($ft | Where-Object { $_.ReprojectionFlags -band 1 }).Count
        $m.GpuMiss      = @($ft | Where-Object { $_.ReprojectionFlags -band 2 }).Count
        $m.Dropped      = ($ft | Measure-Object NumDroppedFrames -Sum).Sum
        $m.MotionFrames = @($ft | Where-Object { $_.ReprojectionFlags -band 8 }).Count
        $gpu = [double[]]@($ft | ForEach-Object { $_.PreSubmitGpuMs + $_.PostSubmitGpuMs } | Where-Object { $_ -gt 0 })
        $m.GpuP50 = Get-Pctl $gpu 0.50; $m.GpuP95 = Get-Pctl $gpu 0.95; $m.GpuP99 = Get-Pctl $gpu 0.99
        $m.CompGpuAvg = [math]::Round(($ft | Measure-Object CompositorRenderGpuMs -Average).Average, 2)
    }
    $m.Luecken = $gaps
    $m.SpielBeendet = $spielEnde
    $m.Messdauer = [math]::Round($elapsed, 1)
    # Lueckenlose Zaehler von SteamVR (pro Spiel) - genauer als die einzelnen Frames
    if ($cs0 -and $cs1 -and $cs1.Pid -eq $scenePid -and $scenePid -and $elapsed -gt 0) {
        $subs = $cs1.NumFrameSubmits - $cs0.NumFrameSubmits
        $pres = $cs1.NumFramePresents - $cs0.NumFramePresents
        $repr = $cs1.NumReprojectedFrames - $cs0.NumReprojectedFrames
        $drop = $cs1.NumDroppedFrames - $cs0.NumDroppedFrames
        if ($subs -gt 0) {
            $m.AppCpuAvg = [math]::Round(($cs1.SumApplicationCPUTimeMS - $cs0.SumApplicationCPUTimeMS) / $subs, 2)
            $m.AppGpuAvg = [math]::Round(($cs1.SumApplicationGPUTimeMS - $cs0.SumApplicationGPUTimeMS) / $subs, 2)
            $m.AppFps = [math]::Round($subs / $elapsed, 1)
        }
        if ($pres -gt 0) {
            $m.DisplayHz = [math]::Round($pres / $elapsed, 1)
            $m.MissRate = [math]::Round(100 * $repr / $pres, 2)
            $m.Dropped = $drop
            $hzNom = if ($m.DisplayHz -ge 105) { 120 } elseif ($m.DisplayHz -ge 80) { 90 } else { [math]::Max(60, [math]::Round($m.DisplayHz)) }
            $m.Budget = [math]::Round(1000 / $hzNom, 2)
        }
        $m.Quelle = 'SteamVR-Zaehler'
    } else { $m.Quelle = 'Einzelframes' }
    if ($m.Frames -ge 30 -and $m.Messdauer -lt 15) { $m.Limit = 'zu kurz' }
    elseif ($m.Frames -ge 30) {
        $B = $m.Budget
        $gpuHigh = $m.GpuP95 -ge 0.85 * $B
        $cpuHigh = $m.AppCpuAvg -ge 0.85 * $B
        if ($m.MissRate -lt 1 -and -not $gpuHigh -and -not $cpuHigh) { $m.Limit = 'OK' }
        elseif (($m.CpuMiss + $m.GpuMiss) -gt 0) {
            $m.Limit = if ($m.GpuMiss -gt $m.CpuMiss) { 'GPU' } elseif ($m.CpuMiss -gt $m.GpuMiss) { 'CPU' } elseif ($gpuHigh) { 'GPU' } else { 'CPU' }
        }
        elseif ($gpuHigh) { $m.Limit = 'GPU' }
        elseif ($cpuHigh) { $m.Limit = 'CPU' }
        else { $m.Limit = 'Unklar' }
    }
    $nv = Get-NvSummary $nvs
    $m.Nvidia = $nv
    $m.CpuAvg = [math]::Round(($cpuAvg | Measure-Object -Average).Average)
    $m.CpuMaxKern = [math]::Round(($cpuMaxCore | Measure-Object -Average).Average)
    $m.Ladezeit = [math]::Round($loadingTicks * 0.5)
    $m.GpuNutzer = @($gpuSum.GetEnumerator() | ForEach-Object {
        $p = Get-Process -Id $_.Key -ErrorAction SilentlyContinue
        $nm = if ($p) { $p.Name } elseif ($_.Key -eq $scenePid -and $procName) { $procName } else { "PID $($_.Key)" }
        [pscustomobject]@{ Name = $nm; GPU = [math]::Round($_.Value / [math]::Max(1, $samples), 1) }
    } | Where-Object GPU -ge 0.5 | Sort-Object GPU -Descending | Select-Object -First 10)

    # ---- Ausgabe
    Write-Head 'Ergebnis'
    if ($spielEnde) { Write-Warn2 "Das Spiel wurde nach $($m.Messdauer) s beendet - ausgewertet wird nur die Zeit davor." }
    if ($m.Limit -eq 'zu kurz') { Write-Warn2 'Zu kurz fuer ein sicheres Urteil (unter 15 s) - bitte erneut messen.' }
    if ($m.Frames -ge 30) {
        Write-Info ("Bildrate Brille: {0} Hz, Spiel liefert {1} FPS, Frame-Budget {2} ms" -f $m.DisplayHz, $m.AppFps, $m.Budget)
        Write-Info ("GPU-Zeit Spiel pro Frame: typisch {0} ms, 95 % <= {1} ms, 99 % <= {2} ms (+ SteamVR {3} ms)" -f $m.GpuP50, $m.GpuP95, $m.GpuP99, $m.CompGpuAvg)
        if ($m.AppCpuAvg) { Write-Info ("CPU-Zeit Spiel pro Frame: {0} ms im Schnitt" -f $m.AppCpuAvg) }
        $col = if ($m.MissRate -lt 1) { 'Green' } elseif ($m.MissRate -lt 5) { 'Yellow' } else { 'Red' }
        Write-Host ("  Verpasste Frames: {0} %  (Grund CPU: {1}, Grund GPU: {2}, verworfen: {3}, Zwischenbilder: {4})" -f $m.MissRate, $m.CpuMiss, $m.GpuMiss, $m.Dropped, $m.MotionFrames) -ForegroundColor $col
        if (-not $appKey) { Write-Info 'Nur SteamVR-Umgebung gemessen (kein Spiel) - fuer eine Bewertung waehrend des Spielens messen.' }
        elseif ($true) { switch ($m.Limit) {
            'OK'  { Write-Ok 'Stabil: praktisch jedes Frame kommt rechtzeitig - keine Doppelbilder.' }
            'GPU' { Write-Bad 'GPU-LIMIT: Die Grafikkarte schafft das Frame-Budget nicht.' }
            'CPU' { Write-Bad 'CPU-LIMIT: Das Spiel wird auf der CPU nicht rechtzeitig fertig (KI, Physik, Draw-Calls).' }
            'Unklar' {
                Write-Warn2 'Frames fehlen, aber weder CPU noch GPU sind am Limit und SteamVR meldet keinen Grund.'
                Write-Info  'Typisch: FPS-Begrenzer/VSync im Spiel, Menue/Pause, Nachladen/Shader-Kompilierung, Brille nicht aufgesetzt.'
            }
        } }
        if ($m.Luecken -gt 0) { Write-Info "Hinweis: $($m.Luecken) kurze Luecken in den Einzelframes (Raten stammen aus den lueckenlosen SteamVR-Zaehlern)." }
    } else {
        Write-Info "GPU-Auslastung im Schnitt: $($nv.UtilAvg) %   CPU: Schnitt $($m.CpuAvg) %, staerkster Kern $($m.CpuMaxKern) %"
    }
    if ($m.Ladezeit -gt 0) { Write-Info "Ladephasen ($($m.Ladezeit) s) wurden nicht mitgezaehlt." }
    Write-Head 'NVIDIA-Treiber'
    Write-NvSummary $nv
    Write-Info "CPU: Schnitt $($m.CpuAvg) %, staerkster Kern im Schnitt $($m.CpuMaxKern) %"
    Write-Head 'GPU-Nutzer (Durchschnitt)'
    foreach ($u in $m.GpuNutzer) {
        $known = $u.Name -match '^(vrcompositor|vrserver|vrmonitor|vrdashboard|vrwebhelper|dwm)$' -or $u.Name -eq $procName
        $note = if ($u.Name -eq $procName) { '(das Spiel)' } elseif ($known) { '(SteamVR/Windows - noetig)' } elseif ($u.GPU -ge 2) { '<- Hintergrund-Last: beim Spielen schliessen' } else { '' }
        Write-Host ("  {0,-28} {1,5} %  {2}" -f $u.Name, $u.GPU, $note) -ForegroundColor ($(if (-not $known -and $u.GPU -ge 2) { 'Yellow' } else { 'Gray' }))
    }

    # ---- Speichern
    $dir = Join-Path $Root 'Messungen'; $null = New-Item -ItemType Directory -Force $dir
    $safe = if ($appKey) { $appKey -replace '[^\w.-]', '_' } else { 'ohne-spiel' }
    $file = Join-Path $dir ("{0}_{1}.json" -f (Get-Date -Format 'yyyy-MM-dd_HH-mm-ss'), $safe)
    [pscustomobject]$m | ConvertTo-Json -Depth 5 | Set-Content $file -Encoding utf8NoBOM
    Write-Info "Messung gespeichert: $file"
    [pscustomobject]$m
}

# ------------------------------------------------------------------ Aktionen
function Invoke-Profil([int]$TargetHz, [string]$ResBasis = 'Display') {
    $hmd = Get-HmdInfo
    $pct = if ($ResBasis -eq 'Display') { Get-DisplayNativePct $hmd } else { 100 }
    $n = @(Get-GameSections (Read-VrSettings)).Count
    Update-VrConfig "profil-$TargetHz" ({
        param($cfg)
        if (-not $cfg['steamvr']) { $cfg['steamvr'] = [ordered]@{} }
        $sv = $cfg['steamvr']
        $sv['preferredRefreshRate']      = $TargetHz
        $sv['motionSmoothing']           = $false
        $sv['supersampleManualOverride'] = $true
        $sv['supersampleScale']          = [math]::Round($pct / 100, 2)
        foreach ($key in @($cfg.Keys)) {
            if ($key -notmatch '^(steam\.app\.|system\.generated\.)') { continue }
            $s = $cfg[$key]
            if ($s -isnot [System.Collections.IDictionary]) { continue }
            $s['motionSmoothingOverride']   = 2      # 2 = erzwungen AUS
            $s['framesToThrottle']          = 0
            $s['additionalFramesToPredict'] = 0
            $s['resolutionScale']           = 100
            $null = $s.Remove('preferredRefreshRate')
        }
    }.GetNewClosure())
    $art = if ($ResBasis -eq 'Display') { 'Display-nativ' } else { 'SteamVR-Treiberwert' }
    Write-Ok "Global: $TargetHz Hz, Render-Aufloesung $pct % ($art, $(Get-EyeRes $hmd ($pct / 100)) pro Auge), Motion Smoothing AUS."
    Write-Ok "$n Spiele auf global gesetzt (Aufloesung 100 % der globalen, keine Drosselung, keine Zwischenbilder)."
    Write-Info 'Hinweis: Die Hz-Einstellung kann zusaetzlich in der PlayStation VR2 App festgelegt sein - dort ebenfalls pruefen.'
}

function Invoke-Aufloesung([int]$Pct) {
    if ($Pct -lt 30 -or $Pct -gt 200) { throw 'Aufloesung muss zwischen 30 und 200 % liegen.' }
    Update-VrConfig "aufloesung-$Pct" ({
        param($cfg)
        if (-not $cfg['steamvr']) { $cfg['steamvr'] = [ordered]@{} }
        $cfg['steamvr']['supersampleManualOverride'] = $true
        $cfg['steamvr']['supersampleScale'] = [math]::Round($Pct / 100, 2)
    }.GetNewClosure())
    $hmd = Get-HmdInfo
    Write-Ok "Globale Aufloesung: $Pct % = $(Get-EyeRes $hmd ($Pct / 100)) pro Auge (Display-nativ = $(Get-DisplayNativePct $hmd) %)."
}

function Invoke-MotionSmoothing {
    $cfg = Read-VrSettings
    $glob = if ($cfg['steamvr']['motionSmoothing'] -eq $false) { 'AUS' } else { 'AN' }
    Write-Head "Motion Smoothing (global aktuell: $glob)"
    Write-Info 'AN  = verpasste Frames werden durch berechnete Zwischenbilder ersetzt (fluessiger, aber Artefakte/Doppelbilder).'
    Write-Info 'AUS = nur echte Frames; verpasste Frames werden nur gedreht wiederholt (Reprojektion).'
    Write-Host '  [1] Global AN    [2] Global AUS    [3] Einzelnes Spiel    [Enter] zurueck'
    $a = Read-Host 'Auswahl'
    switch ($a) {
        { $_ -in '1', '2' } {
            $on = $a -eq '1'
            Update-VrConfig "motionsmoothing-$(if($on){'an'}else{'aus'})" ({ param($c) $c['steamvr']['motionSmoothing'] = $on }.GetNewClosure())
            Write-Ok "Motion Smoothing global $(if($on){'AN'}else{'AUS'}). Spiele mit eigener Einstellung behalten diese."
        }
        '3' {
            $games = @(Get-GameSections $cfg)
            for ($i = 0; $i -lt $games.Count; $i++) {
                $sm = if ($null -ne $games[$i].Smoothing) { $SmoothingName[[int]$games[$i].Smoothing] } else { 'global' }
                Write-Host ("  [{0,2}] {1,-40} {2}" -f ($i + 1), $games[$i].Name, $sm)
            }
            $n = [int](Read-Host 'Spiel-Nummer') - 1
            if ($n -lt 0 -or $n -ge $games.Count) { throw 'Ungueltige Nummer.' }
            $m = Read-Host 'Modus: [0] wie global  [1] AN  [2] AUS  [3] immer AN (auch ohne Engpass)'
            if ($m -notin '0', '1', '2', '3') { throw 'Ungueltiger Modus.' }
            $key = $games[$n].Key
            Update-VrConfig 'motionsmoothing-spiel' ({ param($c) $c[$key]['motionSmoothingOverride'] = [int]$m }.GetNewClosure())
            Write-Ok "$($games[$n].Name): Motion Smoothing = $($SmoothingName[[int]$m])."
        }
    }
}

function Find-GameKey($cfg, [string]$query) {
    $games = Get-GameSections $cfg
    $hit = @($games | Where-Object { $_.Name -like "*$query*" -or $_.Key -like "*$query*" })
    if ($hit.Count -eq 0) { throw "Kein Spiel gefunden zu '$query'. Spiel einmal in VR starten, damit SteamVR einen Eintrag anlegt." }
    if ($hit.Count -gt 1) { throw "Mehrdeutig: $($hit.Name -join ', ') - bitte genauer angeben." }
    $hit[0]
}

function Invoke-Spiel([string]$Query, [int]$GameHz, [int]$Res) {
    $cfg = Read-VrSettings
    $g = Find-GameKey $cfg $Query
    $gk = $g.Key
    Update-VrConfig 'spiel' ({
        param($c)
        $s = $c[$gk]
        $s['motionSmoothingOverride']   = 2
        $s['framesToThrottle']          = 0
        $s['additionalFramesToPredict'] = 0
        $s['resolutionScale']           = $Res
        if ($GameHz -gt 0) {
            $c['steamvr']['enablePerAppFPS'] = $true
            $s['preferredRefreshRate'] = $GameHz
        } else { $null = $s.Remove('preferredRefreshRate') }
    }.GetNewClosure())
    $cfg = Read-VrSettings
    $hzTxt = if ($GameHz) { "$GameHz Hz" } else { "$($cfg['steamvr']['preferredRefreshRate']) Hz (global)" }
    $budget = [math]::Round(1000 / ($(if ($GameHz) { $GameHz } else { $cfg['steamvr']['preferredRefreshRate'] })), 1)
    Write-Ok "$($g.Name): $hzTxt, Aufloesung $Res % der globalen, keine Zwischenbilder. Frame-Budget $budget ms."
    if ($GameHz) { Write-Info 'Bildrate pro Spiel: nach dem ersten Start in SteamVR > Einstellungen > Video > Pro Anwendung pruefen.' }
}

# ------------------------------------------------------------------ OPTIMAL (automatisch)
$Script:MinAppRes = 90      # nie unter 90 % der globalen (Display-nativen) Aufloesung absenken
$Script:Headroom  = 0.85    # Ziel: 95 % der Frames brauchen hoechstens 85 % des Budgets

function Get-Floor5([double]$x) { [int]([math]::Floor($x / 5) * 5) }

# Leitet aus einer Messung Hz und Aufloesung fuer das gemessene Spiel ab.
function Get-Optimierung($m, $cfg) {
    $sv = $cfg['steamvr']
    $globalHz = [int]($sv['preferredRefreshRate'] ?? 120)
    $globalPct = [int][math]::Round(100 * ((Get-GlobalScale $sv) ?? 1.0))
    $sec = $cfg[$m.AppKey]
    $res = [int]($(if ($sec -and $sec['resolutionScale']) { $sec['resolutionScale'] } else { 100 }))
    $hzSet = [int]($(if ($sec -and $sec['preferredRefreshRate']) { $sec['preferredRefreshRate'] } else { $globalHz }))
    $hzNow = if ($m.DisplayHz -ge 105) { 120 } elseif ($m.DisplayHz -ge 80) { 90 } else { $hzSet }
    $cap = [math]::Min(150, (Get-Floor5 (100 / $globalPct * 100)))   # max. = SteamVR-Treiberwert 100 %
    $r = [ordered]@{ Hz = $hzNow; Res = $res; Gruende = @(); Hinweise = @(); HzWirkungslos = $false }
    if ($hzSet -ne $hzNow) {
        $r.HzWirkungslos = $true
        $r.Hinweise += "Eingestellt waren $hzSet Hz, die Brille lief aber mit $hzNow Hz - die Bildrate pro Spiel greift hier nicht. Dann die globale Hz verwenden (Menue 2/3)."
    }
    $B90 = 1000 / 90; $B120 = 1000 / 120; $g = $m.GpuP95; $c = $m.AppCpuAvg

    switch ($m.Limit) {
        'OK' {
            if ($hzNow -eq 90 -and $g -gt 0 -and $g -le 0.80 * $B120 -and $c -le 0.75 * $B120) {
                $r.Hz = 120; $r.Gruende += "Genug Reserve (GPU 95 % <= $g ms) fuer native 120 Hz."
            } elseif ($g -gt 0) {
                $f = ($Headroom * (1000 / $hzNow)) / $g
                $target = [math]::Min($cap, (Get-Floor5 ($res * $f)))
                if ($f -ge 1.15 -and $target -ge $res + 10) {
                    $r.Res = $target; $r.Gruende += "Viel GPU-Reserve - Aufloesung fuer mehr Schaerfe von $res auf $target % (max. SteamVR-Treiberwert)."
                } else { $r.Gruende += 'Laeuft stabil mit passender Reserve - keine Aenderung noetig.' }
            }
        }
        'GPU' {
            $B = 1000 / $hzNow
            if ($hzNow -eq 120) {
                $r.Hz = 90; $B = $B90
                $r.Gruende += "GPU schafft 120 Hz nicht (95 % der Frames brauchen $g ms, Budget $([math]::Round($B120,1)) ms) -> native 90 Hz (Budget 11,1 ms)."
            }
            if ($g -gt $Headroom * $B) {
                $target = [math]::Max([math]::Min($res, $MinAppRes), (Get-Floor5 ($res * $Headroom * $B / $g)))
                if ($target -lt $res) { $r.Res = $target; $r.Gruende += "Aufloesung von $res auf $target % (Untergrenze $MinAppRes % der Display-nativen)." }
                if ($g * $target / $res -gt $Headroom * $B) {
                    $r.Hinweise += 'Reicht voraussichtlich nicht ganz: im Spiel Grafikdetails senken (Schatten, Spiegel, Anti-Aliasing) oder DLSS "Qualitaet" nutzen.'
                }
            }
        }
        'CPU' {
            if ($hzNow -eq 120) { $r.Hz = 90; $r.Gruende += 'CPU schafft 120 Hz nicht -> native 90 Hz (Aufloesung hilft bei CPU-Limit nicht).' }
            $r.Hinweise += 'Im Spiel CPU-Last senken: weniger KI-Gegner, Spiegel-Updates/Rueckspiegel, Sichtweite fuer Objekte, Physik-/Partikeldetails.'
        }
        'Unklar' {
            $r.Gruende += 'Keine Aenderung: Weder CPU noch GPU sind am Limit - Hz/Aufloesung sind nicht die Ursache.'
            $r.Hinweise += 'Im Spiel pruefen: FPS-Begrenzer/VSync aus, VR-Bildrate nicht fest eingestellt. Messung waehrend der Fahrt/des Levels wiederholen (nicht im Menue).'
        }
        default { $r.Gruende += 'Keine Aenderung.'; $r.Hinweise += 'Zu wenig Messdaten - Messung waehrend des Spielens wiederholen (mind. 15 s am Stueck).' }
    }
    $nv = $m.Nvidia
    if ($nv) {
        if ($nv.ThermalPct -ge 5) { $r.Hinweise += 'Die GPU drosselt wegen Temperatur/Hardware - Luftstrom und Luefterkurve pruefen.' }
        if ($nv.VramTotal -and $nv.VramMax -ge 0.92 * $nv.VramTotal) { $r.Hinweise += 'VRAM fast voll - Texturqualitaet im Spiel eine Stufe senken.' }
    }
    $bg = @($m.GpuNutzer | Where-Object { $_.GPU -ge 2 -and $_.Name -ne $m.Prozess -and $_.Name -notmatch '^(vrcompositor|vrserver|vrmonitor|vrdashboard|vrwebhelper|dwm)$' })
    if ($bg) { $r.Hinweise += "Hintergrund-Programme mit GPU-Last beim Spielen schliessen: $($bg.Name -join ', ')." }
    [pscustomobject]$r
}

function Show-NvidiaCheckliste {
    Write-Head 'NVIDIA-Systemsteuerung (manuell, kann nicht automatisch gesetzt werden)'
    Write-Info '3D-Einstellungen verwalten > Globale Einstellungen:'
    Write-Info '  - Energieverwaltungsmodus: Maximale Leistung bevorzugen'
    Write-Info '  - Shader-Cache-Groesse: 10 GB oder Unbegrenzt (weniger Nachlade-Ruckler)'
    Write-Info '  - Vorgerenderte Einzelbilder fuer Virtual Reality: 1'
    Write-Info '  - Virtual Reality - Variable Rate Supersampling: Aus'
    Write-Info '  - Texturfilterung - Qualitaet: Hohe Leistung (optional, kleiner Gewinn)'
    Write-Info 'NVIDIA-Overlay (Alt+Z) / Instant Replay beim VR-Spielen aus.'
}

function Invoke-Optimal {
    Write-Head 'OPTIMAL-Einstellung: Schritt 1 - Grundeinstellungen'
    $hmd = Get-HmdInfo; $nat = Get-DisplayNativePct $hmd
    Update-VrConfig 'optimal-grund' ({
        param($c)
        if (-not $c['steamvr']) { $c['steamvr'] = [ordered]@{} }
        $c['steamvr']['supersampleManualOverride'] = $true
        $c['steamvr']['supersampleScale'] = [math]::Round($nat / 100, 2)
        $c['steamvr']['preferredRefreshRate'] = 120
        $c['steamvr']['enablePerAppFPS'] = $true
    }.GetNewClosure())
    $ms = if ((Read-VrSettings)['steamvr']['motionSmoothing'] -eq $false) { 'AUS (nur echte Frames)' } else { 'AN' }
    Write-Ok "Global: 120 Hz, Display-native Aufloesung $nat %, Bildrate pro Spiel erlaubt. Motion Smoothing bleibt $ms (Menue 9)."
    $w = Get-WindowsState
    if ($w.GameDVR_Enabled -ne 0 -or $w.UsbSuspendAc -ne 0 -or $w.AutoGameModeEnabled -eq 0) { Invoke-Windows } else { Write-Ok 'Windows-Einstellungen bereits optimal.' }
    $nv = Get-NvSummary @(Get-NvSample)
    if ($nv) {
        if ($nv.PowerLimit) { Write-Ok "NVIDIA-Treiber: Strom-Limit $($nv.PowerLimit) W, PCIe $($nv.Pcie)." }
    }
    Show-NvidiaCheckliste

    Write-Head 'Schritt 2 - Spiel messen und automatisch abstimmen'
    if (-not (Test-SteamVRRunning)) { Write-Warn2 'SteamVR laeuft nicht - SteamVR und ein Spiel starten, dann Menue 10 erneut.'; return }
    $m = Invoke-Messung $MessSekunden
    if (-not $m.AppKey) { Write-Warn2 'Kein Spiel erkannt - Schritt 2 uebersprungen.'; return }
    if ($m.Limit -in 'zu kurz', 'unbekannt') { Write-Warn2 'Messung nicht aussagekraeftig - nichts geaendert. Bitte Menue 10 erneut (mind. 15 s spielen).'; return }
    $cfg = Read-VrSettings
    $o = Get-Optimierung $m $cfg
    Write-Head "Empfehlung fuer $($m.Prozess)"
    foreach ($t in $o.Gruende) { Write-Info $t }
    foreach ($t in $o.Hinweise) { Write-Warn2 $t }
    $sec = $cfg[$m.AppKey]
    $curRes = [int]($(if ($sec -and $sec['resolutionScale']) { $sec['resolutionScale'] } else { 100 }))
    $curHz = if ($sec -and $sec['preferredRefreshRate']) { [int]$sec['preferredRefreshRate'] } else { [int]$cfg['steamvr']['preferredRefreshRate'] }
    if ($o.Res -eq $curRes -and ($o.Hz -eq $curHz -or $o.HzWirkungslos)) { Write-Ok 'Einstellungen fuer dieses Spiel sind bereits optimal.'; return }
    $ak = $m.AppKey; $newHz = $o.Hz; $newRes = $o.Res; $gHz = [int]$cfg['steamvr']['preferredRefreshRate']; $skipHz = $o.HzWirkungslos
    Update-VrConfig 'optimal-spiel' ({
        param($c)
        if ($c[$ak] -isnot [System.Collections.IDictionary]) { $c[$ak] = [ordered]@{} }
        $s = $c[$ak]
        $s['resolutionScale'] = $newRes
        $s['framesToThrottle'] = 0
        $s['additionalFramesToPredict'] = 0
        if (-not $skipHz) {
            if ($newHz -ne $gHz) { $s['preferredRefreshRate'] = $newHz } else { $null = $s.Remove('preferredRefreshRate') }
        }
    }.GetNewClosure())
    $eye = Get-EyeRes $hmd ($nat / 100 * $newRes / 100)
    Write-Ok "$($m.Prozess): $(if($skipHz){$curHz}else{$newHz}) Hz, Aufloesung $newRes % der globalen ($eye pro Auge)."
    Write-Info 'Spiel neu starten, damit es wirkt - danach Menue 10 noch einmal zur Kontrolle (das Tool stimmt schrittweise nach).'
}

# ------------------------------------------------------------------ Foveated-Modul (FoveatedModul\bin)
function Test-AntiCheat([string]$dir) {
    @(Get-ChildItem -LiteralPath $dir -Recurse -Depth 3 -ErrorAction SilentlyContinue |
      Where-Object { $_.Name -match '^(EasyAntiCheat|BattlEye|BEService|EAAntiCheat|vgc|xigncode|nProtect|GameGuard)' } |
      Select-Object -First 3 -Expand Name)
}

function Get-PeMachine([string]$file) {
    $fs = [IO.File]::OpenRead($file)
    try { $br = [IO.BinaryReader]::new($fs); $fs.Position = 0x3C; $pe = $br.ReadInt32(); $fs.Position = $pe + 4; $br.ReadUInt16() } finally { $fs.Dispose() }
}

$Script:XrLayerKey  = 'HKCU:\SOFTWARE\Khronos\OpenXR\1\ApiLayers\Implicit'
$Script:XrLayerJson = Join-Path $Root 'FoveatedModul\bin\psvr2_foveated_xr.json'
$Script:XrAppsFile  = Join-Path $Root 'FoveatedModul\bin\psvr2_foveated_xr_apps.txt'

function Get-XrApps { if (Test-Path $XrAppsFile) { @(Get-Content $XrAppsFile | Where-Object { $_ -and $_ -notmatch '^\s*#' } | ForEach-Object { $_.Trim() }) } else { @() } }
function Set-XrApps($apps) { Set-Content $XrAppsFile (@('# Programme (exe-Name), fuer die der OpenXR-Layer aktiv ist') + @($apps | Sort-Object -Unique)) -Encoding ascii }
function Test-XrLayerOn { try { $null -ne (Get-ItemProperty $XrLayerKey -Name $XrLayerJson -ErrorAction Stop) } catch { $false } }

function Invoke-Foveated {
    $bin = Join-Path $Root 'FoveatedModul\bin'
    if (-not (Test-Path (Join-Path $bin 'openvr_api.dll'))) { throw 'Modul nicht gebaut (FoveatedModul\build.cmd ausfuehren).' }
    Write-Head 'Foveated Rendering (Blicksteuerung der PSVR2)'
    Write-Info 'DirectX 11 und 12, OpenVR und OpenXR, NVIDIA-GPU. NICHT fuer Spiele mit Anti-Cheat (Online).'
    $apps = Get-XrApps
    Write-Info "OpenXR-Layer: $(if (Test-XrLayerOn) {'registriert'} else {'aus'})  |  freigegeben: $(if ($apps) { $apps -join ', ' } else { '-' })"
    Write-Host '  OpenVR-Spiele:  [1] installieren   [2] entfernen   [3] Status'
    Write-Host '  OpenXR-Spiele:  [4] Spiel freigeben   [5] Freigabe entfernen   [6] OpenXR-Layer ganz abschalten'
    Write-Host '  [Enter] zurueck'
    $a = Read-Host 'Auswahl'
    if (-not $a) { return }
    if ($a -in '4', '5', '6') { Invoke-FoveatedXr $a; return }
    $dir = (Read-Host 'Spielordner (z.B. D:\Games\MeinSpiel)').Trim('"', ' ')
    if (-not (Test-Path -LiteralPath $dir)) { throw "Ordner nicht gefunden: $dir" }
    $dlls = @(Get-ChildItem -LiteralPath $dir -Recurse -Depth 4 -Filter 'openvr_api*.dll' -ErrorAction SilentlyContinue |
              Where-Object { $_.Name -in 'openvr_api.dll', 'openvr_api_orig.dll' } | Group-Object DirectoryName)
    if (-not $dlls) { throw 'Keine openvr_api.dll gefunden - das Spiel nutzt kein OpenVR (oder OpenXR) und wird nicht unterstuetzt.' }
    foreach ($grp in $dlls) {
        $d = $grp.Name; $cur = Join-Path $d 'openvr_api.dll'; $orig = Join-Path $d 'openvr_api_orig.dll'
        $installed = Test-Path -LiteralPath $orig
        switch ($a) {
            '3' { Write-Info "$d : $(if($installed){'Modul INSTALLIERT'}else{'original'})"; if ($installed -and (Test-Path (Join-Path $d 'psvr2_foveated.log'))) { Get-Content (Join-Path $d 'psvr2_foveated.log') | Select-String -NotMatch 'Blick:' | Select-Object -Last 6 | ForEach-Object { Write-Info "  $_" } } }
            '1' {
                $ac = Test-AntiCheat $dir
                if ($ac) { throw "Anti-Cheat gefunden ($($ac -join ', ')) - Installation abgebrochen, sonst droht eine Sperre." }
                if ($installed) { Write-Info "$d : bereits installiert - aktualisiere Modul."; Copy-Item (Join-Path $bin 'openvr_api.dll') $cur -Force; continue }
                if ((Get-PeMachine $cur) -ne 0x8664) { Write-Warn2 "$d : 32-Bit-Spiel - nicht unterstuetzt, uebersprungen."; continue }
                Rename-Item -LiteralPath $cur 'openvr_api_orig.dll'
                Copy-Item (Join-Path $bin 'openvr_api.dll') $cur
                if (-not (Test-Path (Join-Path $d 'psvr2_foveated.ini'))) { Copy-Item (Join-Path $bin 'psvr2_foveated.ini') $d }
                Write-Ok "$d : Modul installiert (Original gesichert als openvr_api_orig.dll)."
            }
            '2' {
                if (-not $installed) { Write-Info "$d : Modul nicht installiert."; continue }
                Remove-Item -LiteralPath $cur -Force
                Rename-Item -LiteralPath $orig 'openvr_api.dll'
                Remove-Item -LiteralPath (Join-Path $d 'psvr2_foveated.ini'), (Join-Path $d 'psvr2_foveated.log') -ErrorAction SilentlyContinue
                Write-Ok "$d : Modul entfernt, Original wiederhergestellt."
            }
        }
    }
    if ($a -eq '1') {
        Write-Info 'Einstellungen: psvr2_foveated.ini im Spielordner. Protokoll: psvr2_foveated.log.'
        Write-Info 'Wirkung pruefen: Spiel starten, Menue 7 messen - mit enabled=0/1 in der ini vergleichen.'
    }
}

function Invoke-FoveatedXr([string]$a) {
    switch ($a) {
        '4' {
            $exe = (Read-Host 'Pfad zur Spiel-exe (z.B. D:\Games\MeinSpiel\Spiel.exe)').Trim('"', ' ')
            if (-not (Test-Path -LiteralPath $exe) -or $exe -notmatch '\.exe$') { throw "Keine exe-Datei: $exe" }
            $ac = Test-AntiCheat (Split-Path $exe)
            if ($ac) { throw "Anti-Cheat gefunden ($($ac -join ', ')) - Freigabe abgelehnt, sonst droht eine Sperre." }
            if ((Get-PeMachine $exe) -ne 0x8664) { throw '32-Bit-Programm - nicht unterstuetzt.' }
            $name = Split-Path $exe -Leaf
            Set-XrApps (@(Get-XrApps) + $name)
            if (-not (Test-XrLayerOn)) {
                $null = New-Item $XrLayerKey -Force
                New-ItemProperty $XrLayerKey -Name $XrLayerJson -Value 0 -PropertyType DWord -Force | Out-Null
                Write-Ok 'OpenXR-Layer registriert (nur fuer deinen Benutzer, ohne Administratorrechte).'
            }
            Write-Ok "$name freigegeben. Wirkt beim naechsten Spielstart."
            Write-Info 'Einstellungen: FoveatedModul\bin\psvr2_foveated.ini  |  Protokoll: FoveatedModul\bin\psvr2_foveated.log'
            Write-Info 'Hinweis: Spiele, die mit Administratorrechten laufen, laden den Layer aus Sicherheitsgruenden nicht.'
        }
        '5' {
            $apps = @(Get-XrApps)
            if (-not $apps) { Write-Info 'Keine Spiele freigegeben.'; return }
            for ($i = 0; $i -lt $apps.Count; $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $apps[$i]) }
            $n = [int](Read-Host 'Nummer') - 1
            if ($n -lt 0 -or $n -ge $apps.Count) { throw 'Ungueltige Nummer.' }
            Set-XrApps @($apps | Where-Object { $_ -ne $apps[$n] })
            Write-Ok "$($apps[$n]) entfernt."
        }
        '6' {
            if (Test-XrLayerOn) { Remove-ItemProperty $XrLayerKey -Name $XrLayerJson -Force; Write-Ok 'OpenXR-Layer abgemeldet - wird in keinem Spiel mehr geladen.' }
            else { Write-Info 'OpenXR-Layer war nicht registriert.' }
        }
    }
}

# ------------------------------------------------------------------ SteamVR-Haenger (Verbindungsdienst)
function Test-SteamVRNamespaceBroken {
    $log = Join-Path $SteamPath 'logs\vrserver.txt'
    if (-not (Test-Path $log) -or -not (Test-SteamVRRunning)) { return $false }
    $last = (Get-Content $log -Tail 4000 | Select-String 'CSharedResourceNamespaceServer shutting down|SteamVR_Namespace|Startup Complete' | Select-Object -Last 1).Line
    return [bool]($last -match 'shutting down')
}

function Invoke-SteamVRNeustart {
    Write-Head 'SteamVR neu starten'
    $names = 'vrmonitor', 'vrserver', 'vrcompositor', 'vrdashboard', 'vrwebhelper', 'vrstartup'
    Get-Process -Name vrmonitor -ErrorAction SilentlyContinue | ForEach-Object { $null = $_.CloseMainWindow() }
    $d = (Get-Date).AddSeconds(12); while ((Get-Date) -lt $d -and (Get-Process -Name $names -ErrorAction SilentlyContinue)) { Start-Sleep -Milliseconds 500 }
    Get-Process -Name $names -ErrorAction SilentlyContinue | Stop-Process -Force; Start-Sleep 2
    Start-Process 'steam://rungameid/250820'
    $d = (Get-Date).AddSeconds(60); while ((Get-Date) -lt $d -and -not (Get-Process vrcompositor -ErrorAction SilentlyContinue)) { Start-Sleep 1 }
    if (Test-SteamVRRunning) { Write-Ok 'SteamVR laeuft wieder.' } else { Write-Warn2 'SteamVR startet noch - bitte kurz warten.' }
}

function Invoke-Windows {
    $null = New-Backup 'windows'
    Set-ItemProperty 'HKCU:\System\GameConfigStore' -Name GameDVR_Enabled -Value 0 -Type DWord
    $null = New-Item 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' -Force -ErrorAction SilentlyContinue
    Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' -Name AppCaptureEnabled -Value 0 -Type DWord
    Write-Ok 'Xbox Game DVR / Hintergrundaufnahme deaktiviert.'
    $null = New-Item 'HKCU:\Software\Microsoft\GameBar' -Force -ErrorAction SilentlyContinue
    Set-ItemProperty 'HKCU:\Software\Microsoft\GameBar' -Name AutoGameModeEnabled -Value 1 -Type DWord
    Write-Ok 'Windows-Spielmodus aktiviert.'
    powercfg /setacvalueindex SCHEME_CURRENT $UsbGroup $UsbSetting 0 | Out-Null
    powercfg /setactive SCHEME_CURRENT | Out-Null
    if ((Get-UsbSuspendAc) -eq 0) { Write-Ok 'USB-Energiesparen (Netzbetrieb) deaktiviert.' } else { Write-Warn2 'USB-Energiesparen konnte nicht geaendert werden.' }
    Write-Info 'Wirksam ab dem naechsten Spielstart (Game DVR ggf. nach Ab-/Anmelden).'
}

function Invoke-Wiederherstellen {
    $dirs = @(Get-ChildItem $BackupDir -Directory -ErrorAction SilentlyContinue | Sort-Object Name -Descending)
    if (-not $dirs) { Write-Warn2 'Keine Backups vorhanden.'; return }
    Write-Head 'Backups'
    for ($i = 0; $i -lt [math]::Min($dirs.Count, 15); $i++) { Write-Host ("  [{0}] {1}" -f ($i + 1), $dirs[$i].Name) }
    $sel = Read-Host 'Nummer waehlen (Enter = neuestes)'
    $dir = if ($sel) { $dirs[[int]$sel - 1] } else { $dirs[0] }
    $vr = Join-Path $dir.FullName 'steamvr.vrsettings'
    if (Test-Path $vr) { Assert-SteamVRClosed; Copy-Item $vr $VrSettings -Force; Write-Ok 'steamvr.vrsettings wiederhergestellt.' }
    $wj = Join-Path $dir.FullName 'windows.json'
    if (Test-Path $wj) {
        $w = Get-Content $wj -Raw | ConvertFrom-Json
        if ($null -ne $w.GameDVR_Enabled)     { Set-ItemProperty 'HKCU:\System\GameConfigStore' -Name GameDVR_Enabled -Value $w.GameDVR_Enabled -Type DWord }
        if ($null -ne $w.AppCaptureEnabled)   { Set-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\GameDVR' -Name AppCaptureEnabled -Value $w.AppCaptureEnabled -Type DWord }
        if ($null -ne $w.AutoGameModeEnabled) { Set-ItemProperty 'HKCU:\Software\Microsoft\GameBar' -Name AutoGameModeEnabled -Value $w.AutoGameModeEnabled -Type DWord }
        if ($null -ne $w.UsbSuspendAc) { powercfg /setacvalueindex SCHEME_CURRENT $UsbGroup $UsbSetting $w.UsbSuspendAc | Out-Null; powercfg /setactive SCHEME_CURRENT | Out-Null }
        Write-Ok 'Windows-Einstellungen wiederhergestellt.'
    }
}

# ------------------------------------------------------------------ Menue
function Show-Menue {
    while ($true) {
        Write-Host ''
        Write-Host '=====================================================' -ForegroundColor Cyan
        Write-Host '   PSVR2 Master Toolkit (Konsole)  -  Frames am PC'   -ForegroundColor Cyan
        Write-Host '=====================================================' -ForegroundColor Cyan
        try {
            $mcfg = Read-VrSettings; $msv = $mcfg['steamvr'] ?? @{}
            $mhmd = Get-HmdInfo; $mnat = Get-DisplayNativePct $mhmd; $mgs = Get-GlobalScale $msv
            $mres = if ($null -eq $mgs) { 'automatisch' } else { "$([int][math]::Round($mgs * 100)) %" }
            $msm  = if ($msv['motionSmoothing'] -eq $false) { 'AUS' } else { 'AN' }
            $mvr  = if (Test-SteamVRNamespaceBroken) { 'HAENGT (Menue 12)' } elseif (Test-SteamVRRunning) { 'laeuft' } else { 'beendet' }
            Write-Host ("  Aktuell: {0} Hz | Aufloesung {1} (Display-nativ = {2} %) | Motion Smoothing {3} | SteamVR {4}" -f `
                ($msv['preferredRefreshRate'] ?? '?'), $mres, $mnat, $msm, $mvr) -ForegroundColor White
        } catch { }
        Write-Host ''
        Write-Host ' 10  OPTIMAL einstellen  (Grundeinstellungen + Spiel messen + automatisch abstimmen)' -ForegroundColor Green
        Write-Host '  7  Live-Messung beim Spielen (echte Frame-Zeiten, GPU/CPU-Limit, NVIDIA-Daten)'
        Write-Host '  1  Analyse (aendert nichts)'
        Write-Host '  -- manuell --' -ForegroundColor DarkGray
        Write-Host '  2  Profil "Nativ 90 Hz"    (fragt: Display-nativ oder 100 %)'
        Write-Host '  3  Profil "Nativ 120 Hz"   (fragt: Display-nativ oder 100 %)'
        Write-Host '  4  Einzelnes Spiel: eigene Hz (90/120) und Aufloesung'
        Write-Host '  8  Nur Aufloesung aendern  (Display-nativ / 100 % / eigener Wert)'
        Write-Host '  9  Motion Smoothing        (global / pro Spiel an oder aus)'
        Write-Host ' 11  Foveated Rendering      (Blicksteuerung: OpenVR/OpenXR, DirectX 11/12)'
        Write-Host ' 12  SteamVR neu starten     (z.B. wenn Spiele keine Verbindung bekommen)'
        Write-Host '  5  Windows-Bremsen loesen  (Game DVR, USB-Energiesparen, Spielmodus)'
        Write-Host '  6  Wiederherstellen (Backup zurueckspielen)'
        Write-Host '  0  Beenden'
        Write-Host '  Aenderungen wirken auch bei laufendem SteamVR (live) - beim naechsten Spielstart.' -ForegroundColor DarkGray
        $c = Read-Host 'Auswahl'
        try {
            switch ($c) {
                '1' { Invoke-Analyse }
                { $_ -in '2', '3' } {
                    $nat = Get-DisplayNativePct (Get-HmdInfo)
                    $b = Read-Host "Aufloesung: [1] Display-nativ ca. $nat % (empfohlen)  [2] SteamVR 100 % (Treiberwert, sehr GPU-hungrig)"
                    Invoke-Profil ($(if ($c -eq '2') { 90 } else { 120 })) ($(if ($b -eq '2') { 'Treiber' } else { 'Display' }))
                }
                '4' {
                    $games = @(Get-GameSections (Read-VrSettings))
                    for ($i = 0; $i -lt $games.Count; $i++) { Write-Host ("  [{0,2}] {1}" -f ($i + 1), $games[$i].Name) }
                    $n = [int](Read-Host 'Spiel-Nummer') - 1
                    if ($n -lt 0 -or $n -ge $games.Count) { throw 'Ungueltige Nummer.' }
                    $m = Read-Host 'Bildrate: [1] 90 Hz  [2] 120 Hz  [Enter] global'
                    $r = Read-Host 'Aufloesung in % der globalen (Enter = 100 % = wie global)'
                    $gh = switch ($m) { '1' { 90 } '2' { 120 } default { 0 } }
                    Invoke-Spiel $games[$n].Key $gh ($(if ($r) { [int]$r } else { 100 }))
                }
                '5' { Invoke-Windows }
                '6' { Invoke-Wiederherstellen }
                '7' { $null = Invoke-Messung $MessSekunden }
                '9' { Invoke-MotionSmoothing }
                '10' { Invoke-Optimal }
                '11' { Invoke-Foveated }
                '12' { Invoke-SteamVRNeustart }
                '8' {
                    $nat = Get-DisplayNativePct (Get-HmdInfo)
                    $a = Read-Host "Aufloesung: [1] Display-nativ $nat % (empfohlen)  [2] SteamVR 100 %  [3] eigener Wert"
                    $p = switch ($a) { '2' { 100 } '3' { [int](Read-Host 'Prozent (30-200)') } default { $nat } }
                    Invoke-Aufloesung $p
                }
                '0' { return }
                default { Write-Warn2 'Unbekannte Auswahl.' }
            }
        } catch { Write-Bad $_.Exception.Message }
    }
}

switch ($Aktion) {
    'Menue'            { Show-Menue }
    'Analyse'          { Invoke-Analyse }
    'Profil'           { Invoke-Profil $Hz $Basis }
    'Spiel'            { if (-not $Spiel) { throw '-Spiel angeben.' }; Invoke-Spiel $Spiel $SpielHz $Aufloesung }
    'Windows'          { Invoke-Windows }
    'Wiederherstellen' { Invoke-Wiederherstellen }
    'Messung'          { $null = Invoke-Messung $MessSekunden }
    'Optimal'          { Invoke-Optimal }
    'Aufloesung'       { Invoke-Aufloesung ($(if ($Basis -eq 'Treiber') { 100 } elseif ($PSBoundParameters.ContainsKey('Aufloesung')) { $Aufloesung } else { Get-DisplayNativePct (Get-HmdInfo) })) }
}
