param([Parameter(Mandatory=$true)][string]$Text, [int]$Rate = -1)
Add-Type -AssemblyName System.Speech
$s = New-Object System.Speech.Synthesis.SpeechSynthesizer
$s.SelectVoice('Microsoft Hedda Desktop')
$s.Rate = $Rate
$s.Volume = 100
$s.Speak($Text)
