param([Parameter(Mandatory=$true)][string]$Text)
$d = Split-Path -Parent $MyInvocation.MyCommand.Path
$wav = Join-Path $env:TEMP ("ansage_" + [guid]::NewGuid().ToString('N') + ".wav")
$Text | & (Join-Path $d '.venv\Scripts\python.exe') -m piper -m (Join-Path $d 'stimmen\de_DE-thorsten-medium.onnx') -f $wav 2>$null | Out-Null
if (Test-Path $wav) {
  $p = New-Object System.Media.SoundPlayer $wav
  $p.PlaySync()
  Remove-Item $wav -ErrorAction SilentlyContinue
} else { Write-Output 'Piper hat keine Datei erzeugt' }
