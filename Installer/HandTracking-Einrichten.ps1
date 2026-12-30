# Richtet das mitgelieferte Handtracking ein: Dateien (-Source), Python-Umgebung, SteamVR-Treiber. Braucht kein Netz.
# -Repair: nur Python-Umgebung und Treiber-Anmeldung neu (ruft die App selbst auf). -Remove: alles entfernen.
param(
    [Parameter(Mandatory)][string]$Target,   # <Installationsordner>\HandTracking
    [string]$Source = '',                    # entpackter Paketordner HandTracking
    [string]$SteamPath = '',                 # leer: Treiber nicht an-/abmelden (Tests)
    [switch]$Repair,
    [switch]$Remove
)
$ErrorActionPreference = 'Stop'
if ((Split-Path -Leaf $Target) -ne 'HandTracking') { throw "Unerwarteter Zielordner: $Target" }
if (-not $Repair -and -not $Remove -and -not (Test-Path -LiteralPath (Join-Path $Source 'handtracking.ps1'))) { throw "Paketordner unvollstaendig: $Source" }
$ps1 = Join-Path $Target 'handtracking.ps1'; $py = Join-Path $Target '.venv\Scripts\python.exe'

# Treiber: alle anderen psvr2hands-Anmeldungen entfernen, dann (bei $add) die eigene setzen
function Set-Driver($add) {
    if (-not $SteamPath) { return }
    $paths = Join-Path $env:LOCALAPPDATA 'openvr\openvrpaths.vrpath'
    $vr = if (Test-Path -LiteralPath $paths) { Get-Content -LiteralPath $paths -Raw -Encoding UTF8 | ConvertFrom-Json }
    # SteamVR kann in einer zweiten Steam-Bibliothek liegen: dann steht der Ort in openvrpaths
    $reg = @((Join-Path $SteamPath 'steamapps\common\SteamVR')) + @($vr.runtime) | Where-Object { $_ } |
        ForEach-Object { Join-Path $_ 'bin\win64\vrpathreg.exe' } | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
    if (-not $reg) { throw 'SteamVR fehlt. Bitte in Steam „SteamVR“ installieren und die App neu starten.' }
    $own = Join-Path $Target 'treiber\psvr2hands'
    foreach ($d in $vr.external_drivers) {
        if ($d -and (Split-Path -Leaf $d) -eq 'psvr2hands' -and ($d -ne $own -or -not $add)) { & $reg removedriver $d | Out-Null }
    }
    if ($add) { & $reg adddriver $own | Out-Null; if ($LASTEXITCODE -ne 0) { throw 'Treiber psvr2hands liess sich nicht anmelden.' } }
}

if (-not $Repair) {
    # Laufenden Dienst beenden (sonst sind Dateien gesperrt)
    if ((Test-Path -LiteralPath $ps1) -and (Test-Path -LiteralPath $py)) { & powershell.exe -NoProfile -ExecutionPolicy Bypass -File $ps1 stop | Out-Host }
    if ($Remove) {
        Set-Driver $false
        if (Test-Path -LiteralPath $Target) { Remove-Item -LiteralPath $Target -Recurse -Force }
        return
    }
    Write-Output 'Dateien kopieren ...'
    # Eigene Einstellungen und Aufnahmen bleiben bei Updates
    New-Item -ItemType Directory -Force $Target | Out-Null
    $keep = 'einstellungen.json', 'aufnahmen', 'kamera4_T.json'
    Get-ChildItem -LiteralPath $Target -Force | Where-Object Name -notin $keep | Remove-Item -Recurse -Force
    Get-ChildItem -LiteralPath $Source -Force | Where-Object { -not ($_.Name -in $keep -and (Test-Path -LiteralPath (Join-Path $Target $_.Name))) } |
        Copy-Item -Destination $Target -Recurse -Force
}

# Python-Umgebung aus dem mitgelieferten Python; die Pakete liegen in Target\site-packages (per .pth eingebunden)
$base = Join-Path $Target 'python\python.exe'
if (-not (Test-Path -LiteralPath $base) -or -not (Test-Path -LiteralPath (Join-Path $Target 'site-packages'))) {
    throw 'Dateien des Handtrackings fehlen. Bitte das Installationspaket mit Handtracking erneut ausfuehren.'
}
Write-Output 'Python-Umgebung anlegen ...'
& $base -m venv --clear --without-pip (Join-Path $Target '.venv')
if ($LASTEXITCODE -ne 0) { throw 'Python-Umgebung liess sich nicht anlegen. Laeuft das Handtracking noch? Erst beenden.' }
Set-Content -LiteralPath (Join-Path $Target '.venv\Lib\site-packages\handtracking.pth') -Value '..\..\..\site-packages' -Encoding ASCII
Write-Output 'Pakete pruefen ...'
& $py -c "import numpy, cv2, onnxruntime, openvr, mediapipe, scipy"
if ($LASTEXITCODE -ne 0) { throw 'Python-Pakete des Handtrackings lassen sich nicht laden. Bitte das Installationspaket mit Handtracking erneut ausfuehren.' }
Write-Output 'SteamVR-Treiber anmelden ...'
Set-Driver $true
