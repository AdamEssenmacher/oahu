@echo off
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath`) do set "vs=%%i"
if not defined vs exit /b 1
set "target=%PROCESSOR_ARCHITECTURE%"
if /i "%~1"=="win-x64" set "target=amd64"
if /i "%~1"=="win-x64" if /i "%PROCESSOR_ARCHITECTURE%"=="ARM64" set "target=arm64_amd64"
if /i "%~1"=="win-arm64" set "target=arm64"
if /i "%~1"=="win-arm64" if /i "%PROCESSOR_ARCHITECTURE%"=="AMD64" set "target=amd64_arm64"
call "%vs%\VC\Auxiliary\Build\vcvarsall.bat" %target%
if errorlevel 1 exit /b 1
exit /b 0
