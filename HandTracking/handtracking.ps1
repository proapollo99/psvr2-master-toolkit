# Handtracking fuer die App: ein Befehl zum Starten, Stoppen und Abfragen. Startet SteamVR NICHT neu und darf neben einem Spiel laufen.
#   .\handtracking.ps1 start [-Finger sicher|voll]   Dienst im Hintergrund (Standard Finger: Wert aus einstellungen.json, sonst voll)
#   .\handtracking.ps1 stop                         sauber beenden (STOP-Datei, nach 20 s hart)
#   .\handtracking.ps1 status                       laeuft / laeuft nicht, letzte Statuszeile; Exitcode 0 = laeuft
# Voraussetzung: SteamVR laeuft mit aktivem Treiber psvr2hands (sonst beendet sich der Dienst mit Meldung, Exitcode 2).
param([Parameter(Mandatory)][ValidateSet('start', 'stop', 'status')][string]$Aktion, [ValidateSet('sicher', 'voll')][string]$Finger)
$ErrorActionPreference = 'Stop'
$HIER = $PSScriptRoot; $PY = Join-Path $HIER '.venv\Scripts\python.exe'; $A = Join-Path $HIER 'aufnahmen'
$pidDatei = Join-Path $A 'dienst.pid'; New-Item -ItemType Directory $A -Force | Out-Null
function Dienst { if (Test-Path $pidDatei) { $p = Get-Process -Id (Get-Content $pidDatei) -ErrorAction SilentlyContinue; if ($p -and $p.Path -eq (Resolve-Path $PY).Path) { return $p } } }

switch ($Aktion) {
    'start' {
        if (Dienst) { Write-Host "Laeuft schon (PID $((Dienst).Id))."; exit 0 }
        if ($Finger) { & $PY (Join-Path $HIER 'modus.py') zeigen --finger $Finger | Out-Null }
        $log = Join-Path $A ('dienst_' + (Get-Date -Format 'yyyy-MM-dd_HHmmss') + '.log')
        $p = Start-Process -FilePath $PY -ArgumentList @('-u', 'dienst.py') -WorkingDirectory $HIER -RedirectStandardOutput $log -RedirectStandardError "$log.err" -PassThru -WindowStyle Hidden
        Set-Content $pidDatei $p.Id; Start-Sleep 3
        if ($p.HasExited) { Remove-Item $pidDatei -ErrorAction SilentlyContinue; Write-Host "Dienst beendet sich sofort (Exitcode $($p.ExitCode)):"; Get-Content $log, "$log.err" -Tail 5; exit 1 }
        Write-Host "Dienst laeuft (PID $($p.Id)). Log: $log"
    }
    'stop' {
        $p = Dienst
        if ($p) {
            New-Item -ItemType File (Join-Path $A 'STOP') -Force | Out-Null
            if (-not $p.WaitForExit(20000)) { Stop-Process -Id $p.Id -Force; Write-Host 'Dienst hart beendet (reagierte 20 s nicht auf STOP).' } else { Write-Host 'Dienst beendet.' }
        } else { Write-Host 'Kein Dienst aktiv.' }
        Remove-Item $pidDatei, (Join-Path $A 'STOP') -ErrorAction SilentlyContinue
    }
    'status' {
        $p = Dienst; $log = Get-ChildItem $A -Filter 'dienst_*.log' -ErrorAction SilentlyContinue | Sort-Object LastWriteTime | Select-Object -Last 1
        if ($p) { Write-Host "laeuft (PID $($p.Id))"; if ($log) { Get-Content $log.FullName -Tail 1 }; exit 0 }
        Write-Host 'laeuft nicht'; exit 1
    }
}
