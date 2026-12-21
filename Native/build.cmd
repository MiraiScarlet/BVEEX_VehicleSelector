@echo off
rem Builds the native binaries for the 32-bit ATS plugin bridge (requires Visual Studio C++ tools).
rem Output: Native\bin\AtsBridge64.dll (x64), Native\bin\AtsHost32.exe (x86)
setlocal
set HERE=%~dp0
set OUT=%HERE%bin
if not exist "%OUT%" mkdir "%OUT%"

for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -requires Microsoft.VisualStudio.Component.VC.Tools.x86.x64 -property installationPath`) do set VS=%%i
if not defined VS (echo Visual Studio C++ tools not found.& exit /b 1)

call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" x64 >nul || exit /b 1
cl /nologo /O2 /MT /EHsc /utf-8 /LD /Fe"%OUT%\AtsBridge64.dll" /Fo"%OUT%\\" "%HERE%AtsBridge64.cpp" /link /DEF:"%HERE%AtsBridge64.def" user32.lib || exit /b 1

call "%VS%\VC\Auxiliary\Build\vcvarsall.bat" x86 >nul || exit /b 1
rc /nologo /fo"%OUT%\AtsHost32.res" "%HERE%AtsHost32.rc" || exit /b 1
cl /nologo /O2 /MT /EHsc /utf-8 /Fe"%OUT%\AtsHost32.exe" /Fo"%OUT%\\" "%HERE%AtsHost32.cpp" "%OUT%\AtsHost32.res" /link /SUBSYSTEM:WINDOWS shell32.lib user32.lib ole32.lib || exit /b 1

echo OK
