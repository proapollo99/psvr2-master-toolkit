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
rem Eigener Arbeitsordner, sonst die mitgelieferte Quelle
set "SRC=%~dp0PSVR2Toolkit"
if not exist "%SRC%\CMakeLists.txt" set "SRC=%~dp0Treiber-Quelle"
cd /d "%SRC%"
rem libusb (LGPL) liegt nicht im Repo und wird einmalig aus dem Original-Projekt geholt
set "UP=https://raw.githubusercontent.com/BnuuySolutions/PSVR2Toolkit/96e56088d7606f47508d6b0607c957a76698ebfc/externals/libusb-1.0"
for %%f in (libusb-1.0.lib libusb-1.0.dll) do if not exist "externals\libusb-1.0\%%f" curl -fsSL -o "externals\libusb-1.0\%%f" "%UP%/%%f" || (echo libusb-Download fehlgeschlagen & exit /b 1)
rem Bibliotheken auf festem Stand holen (dieses Repo nutzt SHA-256, Git-Submodule auf fremde Repos gehen damit nicht)
call :hole PolyHook_2_0 https://github.com/stevemk14ebr/PolyHook_2_0 f4aee8e47383825469f924903357038b2efd8ca7 || exit /b 1
call :hole SDL https://github.com/libsdl-org/SDL.git 47d14491a6e89322b2a649cdbfb854fccce12cd3 || exit /b 1
set "OUT=out\build\relwithdebinfo"
if not exist %OUT%\build.ninja (
  cmake -B %OUT% -G Ninja -DCMAKE_BUILD_TYPE=RelWithDebInfo -DCMAKE_C_COMPILER=cl.exe -DCMAKE_CXX_COMPILER=cl.exe > "%~dp0configure.log" 2>&1 || (echo CONFIGURE FEHLER - siehe configure.log & exit /b 1)
)
cmake --build %OUT% --target psvr2_openvr_driver_ex > "%~dp0build.log" 2>&1 || (echo BUILD FEHLER - siehe build.log & exit /b 1)
echo BUILD OK
exit /b 0

:hole
set "D=externals\%1"
if exist "%D%\CMakeLists.txt" exit /b 0
echo Hole %1 ...
git init -q "%D%" && git -C "%D%" fetch -q --depth 1 %2 %3 && git -C "%D%" checkout -q FETCH_HEAD && git -C "%D%" submodule update -q --init --recursive || (echo %1 konnte nicht geholt werden & exit /b 1)
exit /b 0
