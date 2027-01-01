@echo off
setlocal
rem The Arm64 VS installer can supply the cross linker without the x86.x64 component ID
rem that Native AOT checks. Use the same developer environment as the text input fixture.
call "%~dp0msvc.cmd" win-x64
if errorlevel 1 exit /b 1
rem Keep build-time analyzers AnyCPU for the Arm64 compiler. The RID selects the app target.
set "Platform="
dotnet publish %* -p:IlcUseEnvironmentalTools=true
