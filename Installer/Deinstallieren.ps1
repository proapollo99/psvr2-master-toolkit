# PSVR2 Master Toolkit – Deinstallation: stellt die PS VR2-App exakt wie vor der Installation wieder her und entfernt die App.
param([switch]$Unattended, [switch]$KeepData, [switch]$NoSteamVRCheck)   # NoSteamVRCheck nur fuer Tests mit Testordner
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
try { $Host.UI.RawUI.WindowTitle = 'PSVR2 Master Toolkit – Deinstallation' } catch {}
function Ok($t) { Write-Host "  [OK] $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  [!] $t" -ForegroundColor DarkYellow }
function Ask($q) { if ($Unattended) { return $true }; $a = Read-Host "  $q [J/n]"; return ($a -eq '' -or $a -match '^[jJyY]') }
function Hash($f) { (Get-FileHash -Algorithm SHA256 -LiteralPath $f).Hash }
function IsSony($f) { if (-not (Test-Path -LiteralPath $f)) { return $false }; try { $s = Get-AuthenticodeSignature -LiteralPath $f; return [bool]($s.SignerCertificate -and $s.SignerCertificate.Subject -match 'Sony Interactive Entertainment') } catch { return $false } }

Write-Host ''
Write-Host '  PSVR2 Master Toolkit deinstallieren' -ForegroundColor Cyan
Write-Host '  Die Treiberdateien der PlayStation VR2 App werden auf den Stand vor der Installation zurueckgesetzt.'
Write-Host '  Danach werden App, Verknuepfungen und (auf Wunsch) Messungen/Berichte entfernt.'
if (-not (Ask 'Jetzt deinstallieren?')) { exit 1 }

# Alle Installationen lesen; massgeblich ist die erste, die den Treiber wirklich getauscht hat
$all = @(Get-ChildItem (Join-Path $Root 'Backups') -Directory -Filter '*_installation' -ErrorAction SilentlyContinue | Sort-Object Name | ForEach-Object {
    $dir = $_.FullName
    try { $j = Get-Content -LiteralPath (Join-Path $dir 'installation.json') -Raw | ConvertFrom-Json; [pscustomobject]@{ Dir = $dir; M = $j } } catch {}
})
$inst = $all | Where-Object { $_.M.Treiber } | Select-Object -First 1
$forceKeep = $false
if ($all.Count -gt 0) {
    $vrRunning = -not $NoSteamVRCheck -and [bool](Get-Process vrserver, vrcompositor -ErrorAction SilentlyContinue)
    if ($vrRunning) {
        if (Ask 'SteamVR laeuft und muss beendet werden. Jetzt beenden?') {
            Get-Process vrserver, vrcompositor, vrmonitor, vrdashboard, vrwebhelper, vrstartup -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
            Start-Sleep 2
            $vrRunning = $false
        } elseif ($inst) { Warn 'Abgebrochen – SteamVR laeuft.'; exit 1 }
    }
    if (-not $inst) { Ok 'Treiber wurde damals nicht verändert – nichts zurueckzusetzen.' }
    elseif (-not (Test-Path -LiteralPath $inst.M.SteamBin)) { Ok 'PlayStation VR2 App nicht mehr installiert – keine Treiberdateien zurueckzusetzen.' }
    else {
        try {
            $m = $inst.M
            $drvName = 'driver_playstation_vr2.dll'; $origName = 'driver_playstation_vr2_orig.dll'
            $drv = Join-Path $m.SteamBin $drvName; $orig = Join-Path $m.SteamBin $origName
            $oldDrv = Join-Path $inst.Dir $drvName; $oldOrig = Join-Path $inst.Dir $origName
            if (IsSony $drv) {
                # Von Steam aktualisiert/repariert: nie eine aeltere Sicherung darueberkopieren
                if ($m.Neu -contains $origName) { Remove-Item -LiteralPath $orig -Force -ErrorAction SilentlyContinue }
                Ok 'Sonys Treiber liegt bereits an seinem Platz und bleibt unveraendert.'
            } elseif ((Test-Path -LiteralPath $oldDrv) -and -not (IsSony $oldDrv) -and (Test-Path -LiteralPath $orig) -and (Test-Path -LiteralPath $oldOrig) -and (Hash $orig) -eq (Hash $oldOrig)) {
                # Vorher war schon ein Toolkit installiert und Sonys Version ist noch dieselbe
                Copy-Item -LiteralPath $oldDrv -Destination $drv -Force
                Ok 'Vorheriger Toolkit-Treiber wiederhergestellt.'
            } elseif (IsSony $orig) {
                # _orig ist immer der neueste Sony-Treiber, ueber dem das Toolkit installiert wurde
                Move-Item -LiteralPath $orig -Destination $drv -Force
                Ok 'Sonys Originaltreiber wiederhergestellt.'
            } else {
                $sony = Get-ChildItem (Join-Path $Root 'Backups') -Recurse -File -Filter 'driver_playstation_vr2*.dll' -ErrorAction SilentlyContinue |
                    Where-Object { IsSony $_.FullName } | Sort-Object LastWriteTime | Select-Object -Last 1
                if (-not $sony) { throw 'Kein Sony-Originaltreiber gefunden.' }
                Copy-Item -LiteralPath $sony.FullName -Destination $drv -Force
                Warn 'Sonys Treiber aus einer Sicherung eingesetzt. Bitte in Steam bei der PlayStation VR2 App „Dateien ueberpruefen“.'
            }
            # Uebrige Toolkit-Dateien; Dateien mit Sony-Signatur nie ersetzen oder loeschen
            foreach ($f in @($m.Vorher) + @($m.Neu)) {
                if (-not $f -or $f -eq $drvName -or $f -eq $origName) { continue }
                $dst = Join-Path $m.SteamBin $f
                if (IsSony $dst) { continue }
                if ($m.Vorher -contains $f) { Copy-Item -LiteralPath (Join-Path $inst.Dir $f) -Destination $dst -Force }
                else { Remove-Item -LiteralPath $dst -Force -ErrorAction SilentlyContinue }
            }
            Ok 'Toolkit-Dateien der PlayStation VR2 App zurueckgesetzt.'
        } catch {
            $forceKeep = $true
            Warn "Treiber nicht zurueckgesetzt: $($_.Exception.Message)"
            Warn 'In Steam bei der PlayStation VR2 App „Dateien ueberpruefen“ stellt Sonys Treiber wieder her.'
        }
    }
    # Von der App ausgeblendeten Laserstrahl zurueckgeben (nur bei beendetem SteamVR, sonst ueberschriebe es die Datei)
    try {
        # SteamPath: die App kann in einer zweiten Bibliothek liegen, config liegt aber im Steam-Ordner (alte Manifeste: aus SteamBin)
        $steam = $all[-1].M.SteamPath
        if (-not $steam -and $all[-1].M.SteamBin -match '^(.*)\\steamapps\\') { $steam = $Matches[1] }
        $cfgFile = if ($steam) { Join-Path $steam 'config\steamvr.vrsettings' }
        if (-not $vrRunning -and -not $NoSteamVRCheck -and $cfgFile -and (Test-Path -LiteralPath $cfgFile)) {
            $c = Get-Content -LiteralPath $cfgFile -Raw -Encoding UTF8 | ConvertFrom-Json
            if ($c.dashboard.laserLength -eq 0 -and $c.dashboard.laserRayWidthScale -eq 0 -and $null -ne $c.dashboard.laserLength) {
                foreach ($k in @(@('laserLength','toolsLaserLengthBefore'), @('laserRayWidthScale','toolsLaserWidthBefore'))) {
                    $old = $c.playstation_vr2_ex.($k[1])
                    if ($null -ne $old) { $c.dashboard.($k[0]) = $old; $c.playstation_vr2_ex.PSObject.Properties.Remove($k[1]) }
                    else { $c.dashboard.PSObject.Properties.Remove($k[0]) }
                }
                [IO.File]::WriteAllText("$cfgFile.neu", ($c | ConvertTo-Json -Depth 32))
                Move-Item -LiteralPath "$cfgFile.neu" -Destination $cfgFile -Force
                Ok 'Laserstrahl in SteamVR wieder eingeblendet.'
            }
        }
    } catch { Warn "Laserstrahl-Einstellung nicht zurueckgesetzt: $($_.Exception.Message)" }
} else { Warn 'Keine Installationssicherung gefunden – Treiberdateien bleiben, wie sie sind.' }

$hs = Join-Path $Root 'HandTracking-Einrichten.ps1'
if (Test-Path -LiteralPath $hs) {
    try {
        $sp = if ($NoSteamVRCheck) { '' } else { (Get-ItemProperty 'HKCU:\Software\Valve\Steam' -ErrorAction SilentlyContinue).SteamPath }
        if (-not $sp -and -not $NoSteamVRCheck) { $sp = 'C:\Program Files (x86)\Steam' }
        & $hs -Target (Join-Path $Root 'HandTracking') -SteamPath $sp -Remove
        Remove-Item -LiteralPath $hs -Force
        Ok 'Handtracking entfernt, Treiber abgemeldet.'
    } catch { $forceKeep = $true; Warn "Handtracking nicht vollstaendig entfernt: $($_.Exception.Message)" }
}
Get-Process PSVR2-Master-Toolkit, PSVR2-Tools -ErrorAction SilentlyContinue | Where-Object { $_.Path -like "$Root*" } | Stop-Process -Force -ErrorAction SilentlyContinue
$desk = Join-Path ([Environment]::GetFolderPath('Desktop')) 'PSVR2 Master Toolkit.lnk'
$menu = Join-Path ([Environment]::GetFolderPath('Programs')) 'PSVR2 Master Toolkit'
$lnk = $null; try { $lnk = (New-Object -ComObject WScript.Shell).CreateShortcut($desk).TargetPath } catch {}
if ($lnk -and $lnk -like "$Root*") { Remove-Item -LiteralPath $desk -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath $menu -Recurse -Force -ErrorAction SilentlyContinue
Ok 'Verknuepfungen entfernt.'
# Eigene OpenXR-Layer (Foveated-Modul, Mixed Reality) abmelden (HKCU); sonst bliebe ein Wert auf eine geloeschte Datei zurueck.
# Nur diese beiden Werte unter dem eigenen Ordner, fremde Layer bleiben.
$xr = [Microsoft.Win32.Registry]::CurrentUser.OpenSubKey('Software\Khronos\OpenXR\1\ApiLayers\Implicit', $true)
if ($xr) {
    try {
        foreach ($rel in @('FoveatedModul\bin\psvr2_foveated_xr.json', 'MixedReality\bin\XR_APILAYER_mr_region.json')) {
            $mine = Join-Path $Root $rel
            if ($null -ne $xr.GetValue($mine)) { $xr.DeleteValue($mine); Ok "OpenXR-Layer abgemeldet: $rel" }
        }
    } finally { $xr.Close() }
}
# Foveated-Proxys aus den Spielordnern zurueckbauen, solange die Liste noch da ist
$dirs = @('App','Werkzeuge','FoveatedModul','Toolkit-Eigenbau')
$games = Join-Path $Root 'FoveatedModul\bin\psvr2_foveated_openvr_games.txt'
if (Test-Path -LiteralPath $games) {
    foreach ($game in (Get-Content -LiteralPath $games -Encoding UTF8 | Where-Object { $_.Trim() })) {
        if (-not (Test-Path -LiteralPath $game)) { continue }   # Spiel/Laufwerk weg: -File waere sonst ein Abbruch
        foreach ($o in (Get-ChildItem -LiteralPath $game -Filter openvr_api_orig.dll -File -Recurse -Depth 4 -ErrorAction SilentlyContinue)) {
            try {
                $cur = Join-Path $o.DirectoryName 'openvr_api.dll'
                # Nur den eigenen Proxy ersetzen: hat Steam die DLL des Spiels erneuert, bleibt sie
                if ((Test-Path -LiteralPath $cur) -and -not [Text.Encoding]::ASCII.GetString([IO.File]::ReadAllBytes($cur)).Contains('openvr_api_orig.')) { continue }
                Move-Item -LiteralPath $o.FullName -Destination $cur -Force
                foreach ($f in 'psvr2_foveated.ini', 'psvr2_foveated.log') { Remove-Item -LiteralPath (Join-Path $o.DirectoryName $f) -Force -ErrorAction SilentlyContinue }
                Ok "Original-openvr_api.dll wiederhergestellt: $($o.DirectoryName)"
            } catch {
                $forceKeep = $true; $dirs = @($dirs | Where-Object { $_ -ne 'FoveatedModul' })
                Warn "Nicht zurueckgebaut (laeuft das Spiel?): $($o.DirectoryName) – $($_.Exception.Message)"
            }
        }
    }
}
foreach ($d in $dirs) { Remove-Item -LiteralPath (Join-Path $Root $d) -Recurse -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath (Join-Path $Root 'PSVR2-Master-Toolkit.root') -Force -ErrorAction SilentlyContinue
$keep = $forceKeep -or $KeepData -or -not (Ask 'Messungen, Berichte und Sicherungen ebenfalls loeschen?')
if (-not $keep) { Set-Location $env:TEMP; Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue; Ok 'Alles entfernt.' }
else { Ok "App entfernt. Messungen/Berichte/Sicherungen bleiben in: $Root" }
if ($forceKeep) { Warn "Nicht alles liess sich zuruecksetzen (siehe oben). Danach Deinstallieren.cmd in diesem Ordner erneut starten." }
Write-Host ''
if (-not $Unattended) { Read-Host '  Fertig (Enter)' | Out-Null }
