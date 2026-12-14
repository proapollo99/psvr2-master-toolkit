@echo off
rem Baut driver_psvr2hands.dll mit den VS 2022 Build Tools (gleiche Werkzeuge wie der Toolkit-Eigenbau).
setlocal
set "BT=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools"
call "%BT%\Common7\Tools\VsDevCmd.bat" -arch=amd64 -host_arch=amd64 -no_logo >nul 2>&1
where cl >nul 2>&1 || (echo Compiler nicht gefunden & exit /b 1)
cd /d "%~dp0"
if not exist bin\win64 mkdir bin\win64
cl /nologo /LD /EHsc /O2 /W4 /std:c++17 /MT /DNDEBUG /I"%~dp0..\extern\openvr\headers" /I"%~dp0src" src\driver.cpp /Fo:bin\ /Fe:bin\win64\driver_psvr2hands.dll /link /INCREMENTAL:NO > build.log 2>&1 || (echo BUILD FEHLER - siehe build.log & type build.log & exit /b 1)
echo BUILD OK
