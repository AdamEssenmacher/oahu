@echo off
setlocal
for /f "usebackq delims=" %%i in (`"%ProgramFiles(x86)%\Microsoft Visual Studio\Installer\vswhere.exe" -latest -products * -property installationPath`) do set "vs=%%i"
if not defined vs exit /b 1
call "%vs%\VC\Auxiliary\Build\vcvarsall.bat" %PROCESSOR_ARCHITECTURE%
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /W4 /WX /EHsc /LD /MT /Fe:OahuTestInput.dll "%~dp0TextInput.cpp" ole32.lib uuid.lib
