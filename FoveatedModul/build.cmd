@echo off
rem Baut das PSVR2-Foveated-Modul:
rem   bin\openvr_api.dll          OpenVR-Proxy (D3D11 + D3D12)
rem   bin\psvr2_foveated_xr.dll   OpenXR-API-Layer (D3D11 + D3D12)
rem   bin\vrtest.exe, gazetest.exe, vftest.exe   Testszenen
setlocal
set ROOT=%~dp0
set "VSW=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
for /f "usebackq delims=" %%i in (`"%VSW%" -latest -products * -property installationPath`) do set "VS=%%i"
if defined VS call "%VS%\VC\Auxiliary\Build\vcvars64.bat" >nul
where cl >nul 2>&1 || (echo C++-Compiler nicht gefunden & exit /b 1)
if not exist "%ROOT%bin" mkdir "%ROOT%bin"
if not exist "%ROOT%obj" mkdir "%ROOT%obj"
set INC=/I"%ROOT%deps\nvapi" /I"%ROOT%deps\psvr2toolkit\projects\common" /I"%ROOT%deps\minhook\include" /I"%ROOT%deps\openxr\include" /I"%ROOT%deps\openvr\headers"
set CXX=cl /nologo /c /O2 /W3 /EHsc /std:c++17 /MT /DUNICODE /D_UNICODE %INC% /Fo"%ROOT%obj\\"

cl /nologo /c /O2 /W3 /MT /Fo"%ROOT%obj\\" "%ROOT%src\vtidx.c" "%ROOT%deps\minhook\src\buffer.c" "%ROOT%deps\minhook\src\hook.c" "%ROOT%deps\minhook\src\trampoline.c" "%ROOT%deps\minhook\src\hde\hde64.c" || exit /b 1
%CXX% "%ROOT%src\core.cpp" "%ROOT%src\openvr_proxy.cpp" "%ROOT%src\xr_layer.cpp" || exit /b 1
set CORE="%ROOT%obj\core.obj" "%ROOT%obj\vtidx.obj" "%ROOT%obj\buffer.obj" "%ROOT%obj\hook.obj" "%ROOT%obj\trampoline.obj" "%ROOT%obj\hde64.obj" "%ROOT%deps\nvapi\amd64\nvapi64.lib" d3d11.lib d3d12.lib user32.lib

link /nologo /DLL /OUT:"%ROOT%bin\openvr_api.dll" /DEF:"%ROOT%src\exports.def" "%ROOT%obj\openvr_proxy.obj" %CORE% || exit /b 1
link /nologo /DLL /OUT:"%ROOT%bin\psvr2_foveated_xr.dll" "%ROOT%obj\xr_layer.obj" %CORE% || exit /b 1

set TCL=cl /nologo /O2 /W3 /EHsc /std:c++17 /MT %INC% /Fo"%ROOT%obj\\"
set VRLIB="%ROOT%deps\openvr\lib\win64\openvr_api.lib"
set XRLIB="%ROOT%deps\openxr_loader_nuget\x\native\x64\release\lib\openxr_loader.lib"
%TCL% /Fe"%ROOT%bin\vrtest.exe"   "%ROOT%testapp\vrtest.cpp"   %VRLIB% d3d11.lib d3dcompiler.lib || exit /b 1
%TCL% /Fe"%ROOT%bin\gazetest.exe" "%ROOT%testapp\gazetest.cpp" %VRLIB% d3d11.lib d3dcompiler.lib || exit /b 1
%TCL% /Fe"%ROOT%bin\vftest.exe"   "%ROOT%testapp\vftest.cpp"   %VRLIB% %XRLIB% d3d11.lib d3d12.lib dxgi.lib d3dcompiler.lib || exit /b 1
copy /y "%ROOT%deps\openxr_loader_nuget\x\native\x64\release\bin\openxr_loader.dll" "%ROOT%bin\" >nul
echo BUILD OK
