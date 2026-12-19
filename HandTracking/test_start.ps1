# Startet einen Handtracking-Test in festen, geprueften Schritten. Bricht bei jedem Problem mit klarer Meldung ab.
#   .\test_start.ps1            Treiber an, SteamVR neu, Live-Pruefung, Dienst mit Aufzeichnung (30 min)
#   .\test_start.ps1 -NurPruefen   ohne Dienst
# Beenden: .\test_stop.ps1  (sauber: Mitschnitt + Videos werden abgeschlossen)
param([switch]$NurPruefen, [int]$Minuten = 30, [int]$Warten = 180, [ValidateSet('quest3','hell','dunkel','controller','unsichtbar')][string]$Aussehen = 'quest3')
$ErrorActionPreference = 'Stop'
$HIER = $PSScriptRoot; $PY = Join-Path $HIER '.venv\Scripts\python.exe'
$CFG = 'C:\Program Files (x86)\Steam\config\steamvr.vrsettings'; $LOG = 'C:\Program Files (x86)\Steam\logs\vrserver.txt'
function Schritt($t) { Write-Host "`n== $t" -ForegroundColor Cyan }

Schritt '1/5 Laeuft ein Spiel?'
if (Get-Process vrserver -ErrorAction SilentlyContinue) {
    $szene = & $PY -c "import openvr; openvr.init(openvr.VRApplication_Utility); print(openvr.VRApplications().getCurrentSceneProcessId()); openvr.shutdown()" 2>$null
    if ($szene -and [int]$szene -ne 0) { throw "Ein Spiel laeuft (Prozess $szene). Erst das Spiel beenden." }
}
Write-Host 'Kein Spiel aktiv.'

Schritt '2/5 Treiber psvr2hands aktivieren (Sicherung der Einstellungen)'
$sich = "$CFG.vor-test-" + (Get-Date -Format 'yyyy-MM-dd_HHmmss'); Copy-Item $CFG $sich
$j = Get-Content $CFG -Raw | ConvertFrom-Json
if (-not $j.driver_psvr2hands) { $j | Add-Member -NotePropertyName driver_psvr2hands -NotePropertyValue ([pscustomobject]@{ enable = $true }) } else { $j.driver_psvr2hands.enable = $true }
[IO.File]::WriteAllText($CFG, ($j | ConvertTo-Json -Depth 20), (New-Object Text.UTF8Encoding $false))
Write-Host "Aktiviert. Sicherung: $sich"

Schritt '3/5 SteamVR neu starten'
$m = Get-Process vrmonitor -ErrorAction SilentlyContinue; if ($m) { [void]$m.CloseMainWindow() }
$t = 0; while ((Get-Process vrserver, vrcompositor, vrmonitor -ErrorAction SilentlyContinue) -and $t -lt 30) { Start-Sleep 1; $t++ }
if (Get-Process vrserver -ErrorAction SilentlyContinue) { throw 'SteamVR laesst sich nicht beenden. Bitte SteamVR von Hand schliessen und erneut starten.' }
$vorher = if (Test-Path $LOG) { (Get-Content $LOG).Count } else { 0 }; Start-Process 'steam://rungameid/250820'
$t = 0; do { Start-Sleep 1; $t++; $neu = if (Test-Path $LOG) { @(Get-Content $LOG) } else { @() }
  if ($neu.Count -lt $vorher) { $vorher = 0 }                     # Log neu angelegt
  $ok = [bool]($neu | Select-Object -Skip $vorher | Select-String -Pattern 'psvr2hands: Treiber bereit' -Quiet) } until ($ok -or $t -ge 60)
if (-not $ok) { throw 'Treiber nach 60 s nicht geladen (vrserver.txt pruefen).' }
Write-Host "SteamVR laeuft, Treiber geladen ($t s)."

Schritt '4/5 Live-Pruefung (Headset aufsetzen, Sense-Controller einschalten)'
& $PY (Join-Path $HIER 'pruef_live.py') --warten $Warten
if ($LASTEXITCODE -ne 0) { throw 'Live-Pruefung NICHT bestanden - Dienst wird nicht gestartet (Ausgabe oben).' }

if ($NurPruefen) { Write-Host "`nNur Pruefung gewuenscht - fertig."; exit 0 }
Schritt "5/5 Dienst mit Aufzeichnung starten ($Minuten min, Aussehen $Aussehen)"
$log = Join-Path $HIER ('aufnahmen\dienst_' + (Get-Date -Format 'yyyy-MM-dd_HHmmss') + '.log')
$p = Start-Process -FilePath $PY -ArgumentList @('-u', 'dienst.py', '--aufzeichnen', '--aussehen', $Aussehen, [string]($Minuten * 60)) `
     -WorkingDirectory $HIER -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
Set-Content (Join-Path $HIER 'aufnahmen\dienst.pid') $p.Id
Write-Host "Dienst laeuft (PID $($p.Id)). Log: $log`nBeenden: .\test_stop.ps1"
& $PY (Join-Path $HIER 'ansage.py') 'Handtracking laeuft. Ansage-Test.' 2>$null   # Hoerprobe im Headset

