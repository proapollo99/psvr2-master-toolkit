# Beendet den Test-Dienst sauber (STOP-Datei: Mitschnitt + Videos werden abgeschlossen) und zeigt die Ergebnisdateien.
#   .\test_stop.ps1               Dienst beenden, Treiber bleibt aktiv
#   .\test_stop.ps1 -TreiberAus   zusaetzlich Treiber deaktivieren + SteamVR neu starten (nur ohne laufendes Spiel)
param([switch]$TreiberAus)
$HIER = $PSScriptRoot; $A = Join-Path $HIER 'aufnahmen'; $PY = Join-Path $HIER '.venv\Scripts\python.exe'
$pidDatei = Join-Path $A 'dienst.pid'
$p = if (Test-Path $pidDatei) { Get-Process -Id (Get-Content $pidDatei) -ErrorAction SilentlyContinue }
if ($p) {
    New-Item -ItemType File (Join-Path $A 'STOP') -Force | Out-Null
    if (-not $p.WaitForExit(20000)) { Write-Host 'Dienst reagiert nicht auf STOP (20 s) - wird beendet (Mitschnitt der letzten Minute kann fehlen).'; Stop-Process -Id $p.Id -Force }
    Write-Host 'Dienst beendet.'
} else { Write-Host 'Kein Test-Dienst aktiv.' }
Remove-Item $pidDatei, (Join-Path $A 'STOP') -ErrorAction SilentlyContinue
Get-ChildItem $A -File | Where-Object { $_.LastWriteTime -gt (Get-Date).AddHours(-3) -and $_.Name -match '^(test_|mitschnitt_|dienst_)' } |
    Sort-Object LastWriteTime | Format-Table Name, @{n = 'MB'; e = { [math]::Round($_.Length / 1MB, 1) } }, LastWriteTime -AutoSize | Out-String | Write-Host
$mit = Get-ChildItem $A -Filter 'mitschnitt_*.pkl' | Sort-Object LastWriteTime | Select-Object -Last 1
if ($mit -and $mit.LastWriteTime -gt (Get-Date).AddHours(-3)) {
    Write-Host "`nAbgleich Kamerahand gegen gehaltene Controller ($($mit.Name)):"
    & $PY (Join-Path $HIER 'controller_abgleich.py') $mit.FullName 2>&1 | ForEach-Object { Write-Host "   $_" }
}
if ($TreiberAus) {
    $szene = & $PY -c "import openvr; openvr.init(openvr.VRApplication_Utility); print(openvr.VRApplications().getCurrentSceneProcessId()); openvr.shutdown()" 2>$null
    if ($szene -and [int]$szene -ne 0) { Write-Host "Spiel laeuft (Prozess $szene) - Treiber bleibt an."; exit 1 }
    $CFG = 'C:\Program Files (x86)\Steam\config\steamvr.vrsettings'; $j = Get-Content $CFG -Raw | ConvertFrom-Json
    $j.driver_psvr2hands.enable = $false; [IO.File]::WriteAllText($CFG, ($j | ConvertTo-Json -Depth 20), (New-Object Text.UTF8Encoding $false))
    $m = Get-Process vrmonitor -ErrorAction SilentlyContinue; if ($m) { [void]$m.CloseMainWindow() }
    $t = 0; while ((Get-Process vrserver -ErrorAction SilentlyContinue) -and $t -lt 30) { Start-Sleep 1; $t++ }
    Start-Process 'steam://rungameid/250820'; Write-Host 'Treiber deaktiviert, SteamVR neu gestartet.'
}

