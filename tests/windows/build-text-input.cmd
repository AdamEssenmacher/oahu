@echo off
setlocal
call "%~dp0msvc.cmd" %1
if errorlevel 1 exit /b 1
cl /nologo /std:c++17 /W4 /WX /EHsc /LD /MT /Fe:OahuTestInput.dll "%~dp0TextInput.cpp" ole32.lib uuid.lib
