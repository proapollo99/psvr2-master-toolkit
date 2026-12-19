@echo off
rem Baut und startet den Anmeldetest gegen die gebaute Treiber-DLL (ohne SteamVR).
setlocal
call "C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools\Common7\Tools\VsDevCmd.bat" -arch=amd64 -host_arch=amd64 -no_logo >nul 2>&1
cd /d "%~dp0"
if not exist ..\bin\test mkdir ..\bin\test
cl /nologo /EHsc /O2 /W3 /std:c++17 /MT /I"..\..\extern\openvr\headers" /I"..\src" test_anmeldung.cpp /Fo:..\bin\test\ /Fe:..\bin\test\test_anmeldung.exe >..\bin\test\build.log 2>&1 || (type ..\bin\test\build.log & exit /b 1)
..\bin\test\test_anmeldung.exe ..\bin\win64\driver_psvr2hands.dll
