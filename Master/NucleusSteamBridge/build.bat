@echo off
setlocal

set "VSWHERE=%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe"
if not exist "%VSWHERE%" (
    echo ERROR: vswhere.exe not found.
    exit /b 1
)

for /f "usebackq tokens=*" %%i in (`"%VSWHERE%" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set "VSDIR=%%i"
if not defined VSDIR (
    echo ERROR: Visual Studio C++ build tools not found.
    exit /b 1
)

set "ROOT=%~dp0"
set "OUTDIR=%ROOT%..\NucleusCoopTool\copyoutput\utils\SteamBridge"
if not exist "%OUTDIR%" mkdir "%OUTDIR%"
if not exist "%ROOT%build\x64" mkdir "%ROOT%build\x64"
if not exist "%ROOT%build\x86" mkdir "%ROOT%build\x86"

echo === Building NucleusSteamBridge64.exe (x64) ===
call "%VSDIR%\VC\Auxiliary\Build\vcvars64.bat" >nul
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 /WX /DUNICODE /D_UNICODE ^
    "%ROOT%src\main.cpp" ^
    /Fo"%ROOT%build\x64\\" ^
    /Fe"%OUTDIR%\NucleusSteamBridge64.exe" ^
    /link /SUBSYSTEM:CONSOLE kernel32.lib
if errorlevel 1 exit /b 1

echo === Building NucleusSteamBridge32.exe (x86) ===
call "%VSDIR%\VC\Auxiliary\Build\vcvars32.bat" >nul
cl /nologo /O2 /MT /EHsc /std:c++17 /W4 /WX /DUNICODE /D_UNICODE ^
    "%ROOT%src\main.cpp" ^
    /Fo"%ROOT%build\x86\\" ^
    /Fe"%OUTDIR%\NucleusSteamBridge32.exe" ^
    /link /SUBSYSTEM:CONSOLE kernel32.lib
if errorlevel 1 exit /b 1

echo Done:
echo   %OUTDIR%\NucleusSteamBridge64.exe
echo   %OUTDIR%\NucleusSteamBridge32.exe
exit /b 0
