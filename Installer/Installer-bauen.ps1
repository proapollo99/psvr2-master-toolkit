# Baut die All-in-One-Installationsdatei „PSVR2-Master-Toolkit-Installation.exe“ (eine einzige Datei).
# Inhalt: App + .NET-Laufzeit (vom eigenen PC, kein Download), Eigenbau-Treiber, offizielle Toolkit-Dateien,
# Toolkit-Einrichtungsprogramm, Foveated-Modul, Installations-/Deinstallationsskripte mit Anleitung.
# -HandTracking <Ordner>: Handtracking und eigene Python-Umgebung beilegen (nachtrainiertes Netz: nicht kommerziell)
param([string]$HandTracking = '', [string]$Python = (Join-Path $env:LOCALAPPDATA 'Programs\Python\Python313'))
$ErrorActionPreference = 'Stop'
$Proj = Split-Path -Parent (Split-Path -Parent $MyInvocation.MyCommand.Path)
$Inst = Join-Path $Proj 'Installer'
$Out = Join-Path $Inst 'Ausgabe'
$Stage = Join-Path $env:TEMP 'psvr2master_stage'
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
$steam = Find-SteamPath
if (-not $steam) { throw 'Steam nicht gefunden.' }
$bin = Join-Path $steam 'steamapps\common\PlayStation VR2 App\SteamVR_Plug-In\bin\win64'
# .NET 11: erst DOTNET_ROOT, dann benutzerlokales SDK, dann die globale Installation – genommen wird, wo die Desktop-Laufzeit 11 liegt
$dotnet = @($env:DOTNET_ROOT, (Join-Path $env:LOCALAPPDATA 'Microsoft\dotnet-sdk11'), 'C:\Program Files\dotnet') |
    Where-Object { $_ -and (Test-Path (Join-Path $_ 'shared\Microsoft.WindowsDesktop.App')) -and
                   (Get-ChildItem (Join-Path $_ 'shared\Microsoft.WindowsDesktop.App') -Directory | Where-Object Name -like '11.*') } |
    Select-Object -First 1
if (-not $dotnet) { throw '.NET 11 (Desktop-Laufzeit + SDK) nicht gefunden.' }
$rt = (Get-ChildItem (Join-Path $dotnet 'shared\Microsoft.WindowsDesktop.App') -Directory | Where-Object Name -like '11.*' |
       Sort-Object { [version]($_.Name -replace '-.*$', '') } | Select-Object -Last 1).Name
if (-not (Test-Path (Join-Path $dotnet "shared\Microsoft.NETCore.App\$rt")) -or -not (Test-Path (Join-Path $dotnet "host\fxr\$rt"))) { throw ".NET-Laufzeit $rt unvollstaendig in $dotnet" }

function Say($t) { Write-Host "-> $t" -ForegroundColor Cyan }
if (Test-Path $Stage) { Remove-Item $Stage -Recurse -Force }
$P = Join-Path $Stage 'payload'
New-Item -ItemType Directory -Force $P, $Out | Out-Null

Say 'App bauen (Release)'
# Veroeffentlichen statt nur bauen: nur dabei schreibt das SDK die Laufzeit-Suche (zuerst App\dotnet) in die EXE
& (Join-Path $dotnet 'dotnet.exe') publish (Join-Path $Proj 'Desktop\FramePacer.csproj') -c Release -r win-x64 --self-contained false -o (Join-Path $P 'App') -p:DebugType=none -p:DebugSymbols=false -nologo -v q | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Veroeffentlichen der App fehlgeschlagen' }
Get-ChildItem (Join-Path $P 'App') -Filter *.pdb | Remove-Item -Force

Say ".NET-Laufzeit $rt beilegen (App\dotnet)"
$d = Join-Path $P 'App\dotnet'
New-Item -ItemType Directory -Force (Join-Path $d "host\fxr\$rt"), (Join-Path $d 'shared') | Out-Null
Copy-Item (Join-Path $dotnet "host\fxr\$rt\*") (Join-Path $d "host\fxr\$rt") -Recurse -Force
foreach ($fw in 'Microsoft.NETCore.App', 'Microsoft.WindowsDesktop.App') {
    New-Item -ItemType Directory -Force (Join-Path $d "shared\$fw") | Out-Null
    Copy-Item (Join-Path $dotnet "shared\$fw\$rt") (Join-Path $d "shared\$fw\$rt") -Recurse -Force
}
foreach ($lic in 'LICENSE.txt', 'ThirdPartyNotices.txt') { if (Test-Path (Join-Path $dotnet $lic)) { Copy-Item (Join-Path $dotnet $lic) $d } }

Say 'Eigenbau-Treiber und offizielle Toolkit-Dateien'
$tkT = Join-Path $P 'Toolkit-Eigenbau\Treiber'; $tkF = Join-Path $P 'Toolkit-Eigenbau\Toolkit-Dateien'
New-Item -ItemType Directory -Force $tkT, $tkF | Out-Null
# Treiberquelle: lokaler Klon PSVR2Toolkit oder die mitgelieferte Treiber-Quelle aus dem Repo
$src = 'PSVR2Toolkit', 'Treiber-Quelle' | ForEach-Object { Join-Path $Proj "Toolkit-Eigenbau\$_" } |
    Where-Object { Test-Path (Join-Path $_ 'out\build\relwithdebinfo\bin\driver_playstation_vr2.dll') } | Select-Object -First 1
if (-not $src) { throw 'Treiber nicht gebaut: zuerst Toolkit-Eigenbau\build.cmd ausführen.' }
Copy-Item (Join-Path $src 'out\build\relwithdebinfo\bin\driver_playstation_vr2.dll') $tkT
# Im DLL-Kopf steht der volle Pfad der .pdb vom Bau-PC: nur den Dateinamen ausliefern (gleiche Laenge)
$dll = Join-Path $tkT 'driver_playstation_vr2.dll'; $l1 = [Text.Encoding]::GetEncoding(28591)
$t = [regex]::Replace($l1.GetString([IO.File]::ReadAllBytes($dll)), '[A-Za-z]:\\[^\x00]*\\([^\\\x00]+\.pdb)', { param($m) $m.Groups[1].Value.PadRight($m.Length, [char]0) })
[IO.File]::WriteAllBytes($dll, $l1.GetBytes($t))
foreach ($f in 'libcrossipc.dll','libusb-1.0.dll','psvr2_toolkit_capi.dll','psvr2_toolkit_capi_loader.dll','psvr2_toolkit_capi_test.exe','psvr2_toolkit_legacy_ipc_server.exe','SDL3.dll','PSVR2Toolkit.VRCFT.dll','module.json') {
    if (Test-Path (Join-Path $bin $f)) { Copy-Item (Join-Path $bin $f) $tkF } else { Write-Warning "fehlt: $f" }
}
Copy-Item (Join-Path $src 'LICENSE') (Join-Path $P 'Toolkit-Eigenbau\LICENSE-PSVR2Toolkit.txt')

Say 'Toolkit-Einrichtungsprogramm (Blick-Kalibrierung) und Foveated-Modul'
# Nur ausdruecklich genannte Dateien: nie Logs, Freigabelisten oder Testprogramme vom Bau-PC ausliefern
New-Item -ItemType Directory -Force (Join-Path $P 'Werkzeuge') | Out-Null
Copy-Item (Join-Path $Proj 'Werkzeuge\PSVR2Toolkit.UnitySetup') (Join-Path $P 'Werkzeuge') -Recurse -Force
$fv = Join-Path $P 'FoveatedModul\bin'; New-Item -ItemType Directory -Force $fv | Out-Null
foreach ($f in 'bin\openvr_api.dll', 'bin\psvr2_foveated_xr.dll', 'src\psvr2_foveated_xr.json', 'src\psvr2_foveated.ini') {
    Copy-Item (Join-Path $Proj "FoveatedModul\$f") $fv
}

if ($HandTracking) {
    Say 'Handtracking und Python beilegen (Pakete werden beim Bauen geladen, dafuer ist Netz noetig)'
    if (-not (Test-Path (Join-Path $HandTracking 'handtracking.ps1'))) { throw "Kein Handtracking-Ordner: $HandTracking" }
    if (-not (Test-Path (Join-Path $Python 'python.exe'))) { throw "Python 3.13 nicht gefunden: $Python" }
    $h = Join-Path $P 'HandTracking'
    # Nie ausliefern: Aufnahmen, Kamera-Einmessung, Arbeitsnotizen, Sprachausgabe (piper ist GPL; die App braucht sie nicht)
    robocopy $HandTracking $h /E /XD .venv aufnahmen __pycache__ .git stimmen /XF *.pyc kamera4_T.json LIESMICH.md UEBERGABE.md *_lauf7.onnx test_* /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Handtracking-Dateien nicht kopiert' }
    robocopy $Python (Join-Path $h 'python') /E /XD (Join-Path $Python 'Lib\site-packages') (Join-Path $Python 'Doc') (Join-Path $Python 'Scripts') __pycache__ /NFL /NDL /NJH /NJS /NP | Out-Null
    if ($LASTEXITCODE -ge 8) { throw 'Python nicht kopiert' }
    # Visual-C++-Laufzeit neben python.exe (app-lokal erlaubt): der Ziel-PC braucht dann kein Redistributable
    foreach ($f in 'msvcp140.dll', 'msvcp140_1.dll', 'vcruntime140.dll', 'vcruntime140_1.dll', 'vcomp140.dll', 'concrt140.dll') {
        $dll = Join-Path $env:WINDIR "System32\$f"
        if (-not (Test-Path $dll)) { throw "Visual-C++-Laufzeit fehlt auf dem Bau-PC: $f" }
        Copy-Item $dll (Join-Path $h 'python') -Force
    }
    $req = Join-Path $h "requirements.txt"; (Get-Content $req) -notmatch "^piper-tts" | Set-Content $req -Encoding ASCII
    & (Join-Path $Python 'python.exe') -m pip install --disable-pip-version-check --only-binary=:all: --no-compile --target (Join-Path $h 'site-packages') -r $req | Out-Host
    if ($LASTEXITCODE -ne 0) { throw 'Python-Pakete nicht geladen (Netz vorhanden?). Kein Paket erzeugt.' }
    # Startprogramme und Zwischendateien von pip enthalten Pfade des Bau-PCs (auch den Benutzernamen)
    Remove-Item (Join-Path $h 'site-packages\bin') -Recurse -Force -ErrorAction SilentlyContinue
    Get-ChildItem (Join-Path $h 'site-packages') -Recurse -Directory -Filter __pycache__ | Remove-Item -Recurse -Force
}

Say 'payload.zip packen'
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip = Join-Path $Stage 'payload.zip'
[System.IO.Compression.ZipFile]::CreateFromDirectory($P, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $false)
foreach ($f in 'Installieren.ps1', 'Installieren.cmd', 'Deinstallieren.ps1', 'Deinstallieren.cmd', 'LIESMICH.txt') { Copy-Item (Join-Path $Inst $f) $Stage }
Copy-Item (Join-Path $Proj 'LICENSE') (Join-Path $Stage 'LICENSE.txt')
"{0:N0} MB gepackt" -f ((Get-Item $zip).Length / 1MB) | Out-Host

Say 'Einzelne Installationsdatei erzeugen (IExpress)'
$name = 'PSVR2-Master-Toolkit-Installation'
$target = Join-Path $Out "$name.exe"
$files = 'Installieren.cmd', 'Installieren.ps1', 'Deinstallieren.ps1', 'Deinstallieren.cmd', 'LIESMICH.txt', 'LICENSE.txt', 'payload.zip'
if ($HandTracking) { Copy-Item (Join-Path $Inst 'HandTracking-Einrichten.ps1') $Stage; $files += 'HandTracking-Einrichten.ps1' }
$sed = @"
[Version]
Class=IEXPRESS
SEDVersion=3
[Options]
PackagePurpose=InstallApp
ShowInstallProgramWindow=0
HideExtractAnimation=0
UseLongFileName=1
InsideCompressed=0
CAB_FixedSize=0
CAB_ResvCodeSigning=0
RebootMode=N
InstallPrompt=
DisplayLicense=
FinishMessage=
TargetName=$target
FriendlyName=PSVR2 Master Toolkit – Installation
AppLaunched=cmd /c Installieren.cmd
PostInstallCmd=<None>
AdminQuietInstCmd=
UserQuietInstCmd=
SourceFiles=SourceFiles
[Strings]
$(for ($i = 0; $i -lt $files.Count; $i++) { "FILE$i=`"$($files[$i])`"`r`n" })
[SourceFiles]
SourceFiles0=$Stage\
[SourceFiles0]
$(for ($i = 0; $i -lt $files.Count; $i++) { "%FILE$i%=`r`n" })
"@
$sedFile = Join-Path $Stage 'installer.sed'
Set-Content -LiteralPath $sedFile -Value $sed -Encoding ASCII
if (Test-Path $target) { Remove-Item $target -Force }
& "$env:WINDIR\System32\iexpress.exe" /N /Q $sedFile | Out-Null
for ($i = 0; $i -lt 600 -and -not (Test-Path $target); $i++) { Start-Sleep 1 }
Start-Sleep 2
# Zusaetzlich als ZIP (falls ein Virenscanner IExpress-Dateien blockiert)
$zipOut = Join-Path $Out "$name.zip"
if (Test-Path $zipOut) { Remove-Item $zipOut -Force }
$z = [System.IO.Compression.ZipFile]::Open($zipOut, 'Create')
foreach ($f in $files) { [void][System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile($z, (Join-Path $Stage $f), $f, [System.IO.Compression.CompressionLevel]::NoCompression) }
$z.Dispose()
Get-ChildItem $Out | Select-Object Name, @{n='MB';e={[math]::Round($_.Length/1MB,1)}} | Format-Table -AutoSize | Out-Host
