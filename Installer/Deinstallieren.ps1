# PSVR2 Master Toolkit – Deinstallation: stellt die PS VR2-App exakt wie vor der Installation wieder her und entfernt die App.
param([switch]$Unattended, [switch]$KeepData, [switch]$NoSteamVRCheck)   # NoSteamVRCheck nur fuer Tests mit Testordner
$ErrorActionPreference = 'Stop'
$Root = Split-Path -Parent $MyInvocation.MyCommand.Path
try { $Host.UI.RawUI.WindowTitle = 'PSVR2 Master Toolkit – Deinstallation' } catch {}
function Ok($t) { Write-Host "  [OK] $t" -ForegroundColor Green }
function Warn($t) { Write-Host "  [!] $t" -ForegroundColor DarkYellow }
function Ask($q) { if ($Unattended) { return $true }; $a = Read-Host "  $q [J/n]"; return ($a -eq '' -or $a -match '^[jJyY]') }

Write-Host ''
Write-Host '  PSVR2 Master Toolkit deinstallieren' -ForegroundColor Cyan
Write-Host '  Die Treiberdateien der PlayStation VR2 App werden auf den Stand vor der Installation zurueckgesetzt.'
Write-Host '  Danach werden App, Verknuepfungen und (auf Wunsch) Messungen/Berichte entfernt.'
if (-not (Ask 'Jetzt deinstallieren?')) { exit 1 }

# Erste Installation finden (= Zustand vor PSVR2 Master Toolkit)
$inst = Get-ChildItem (Join-Path $Root 'Backups') -Directory -Filter '*_installation' -ErrorAction SilentlyContinue | Sort-Object Name | Select-Object -First 1
if ($inst -and (Test-Path (Join-Path $inst.FullName 'installation.json'))) {
    $m = Get-Content (Join-Path $inst.FullName 'installation.json') -Raw | ConvertFrom-Json
    if ($m.Treiber) {
        if (-not $NoSteamVRCheck -and (Get-Process vrserver, vrcompositor -ErrorAction SilentlyContinue)) {
            if (Ask 'SteamVR laeuft und muss beendet werden. Jetzt beenden?') {
                Get-Process vrserver, vrcompositor, vrmonitor, vrdashboard, vrwebhelper, vrstartup -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
                Start-Sleep 2
            } else { Warn 'Abgebrochen – SteamVR laeuft.'; exit 1 }
        }
        foreach ($f in $m.Vorher) { Copy-Item -LiteralPath (Join-Path $inst.FullName $f) -Destination (Join-Path $m.SteamBin $f) -Force }
        foreach ($f in $m.Neu) { Remove-Item -LiteralPath (Join-Path $m.SteamBin $f) -Force -ErrorAction SilentlyContinue }
        Ok 'Treiberdateien der PlayStation VR2 App wiederhergestellt (Stand vor der Installation).'
    } else { Ok 'Treiber wurde damals nicht verändert – nichts zurueckzusetzen.' }
} else { Warn 'Keine Installationssicherung gefunden – Treiberdateien bleiben, wie sie sind.' }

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
foreach ($d in @('App','Werkzeuge','FoveatedModul','Toolkit-Eigenbau')) { Remove-Item -LiteralPath (Join-Path $Root $d) -Recurse -Force -ErrorAction SilentlyContinue }
Remove-Item -LiteralPath (Join-Path $Root 'PSVR2-Master-Toolkit.root') -Force -ErrorAction SilentlyContinue
$keep = $KeepData -or -not (Ask 'Messungen, Berichte und Sicherungen ebenfalls loeschen?')
if (-not $keep) { Set-Location $env:TEMP; Remove-Item -LiteralPath $Root -Recurse -Force -ErrorAction SilentlyContinue; Ok 'Alles entfernt.' }
else { Ok "App entfernt. Messungen/Berichte/Sicherungen bleiben in: $Root" }
Write-Host ''
if (-not $Unattended) { Read-Host '  Fertig (Enter)' | Out-Null }
