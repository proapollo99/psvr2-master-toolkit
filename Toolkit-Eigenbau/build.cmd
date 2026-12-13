@echo off
rem Baut den PSVR2-Toolkit-Treiber (Eigenbau) wie die offiziellen Releases (RelWithDebInfo) mit den VS 2022 Build Tools.
rem Nur der Treiber driver_playstation_vr2.dll wird gebaut und spaeter getauscht -
rem CAPI (psvr2_toolkit_capi.dll) und libcrossipc.dll bleiben die offiziellen Dateien (volle Kompatibilitaet).
setlocal
set "BT=C:\Program Files (x86)\Microsoft Visual Studio\2022\BuildTools"
set "CM=%BT%\Common7\IDE\CommonExtensions\Microsoft\CMake"
call "%BT%\Common7\Tools\VsDevCmd.bat" -arch=amd64 -host_arch=amd64 -no_logo >nul 2>&1
where cl >nul 2>&1 || (echo Compiler nicht gefunden & exit /b 1)
set "PATH=%CM%\CMake\bin;%CM%\Ninja;%PATH%"
cd /d "%~dp0PSVR2Toolkit"
set "OUT=out\build\relwithdebinfo"
if not exist %OUT%\build.ninja (
  cmake -B %OUT% -G Ninja -DCMAKE_BUILD_TYPE=RelWithDebInfo -DCMAKE_C_COMPILER=cl.exe -DCMAKE_CXX_COMPILER=cl.exe > "%~dp0configure.log" 2>&1 || (echo CONFIGURE FEHLER - siehe configure.log & exit /b 1)
)
cmake --build %OUT% --target psvr2_openvr_driver_ex > "%~dp0build.log" 2>&1 || (echo BUILD FEHLER - siehe build.log & exit /b 1)
echo BUILD OK
