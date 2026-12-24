@echo off
rem Builds both apps with the compiler that is part of Windows.
cd /d "%~dp0"
set CSC=%WINDIR%\Microsoft.NET\Framework64\v4.0.30319\csc.exe
"%CSC%" /nologo /optimize /target:winexe /out:WoT-Loading-Doctor.exe src\Doctor.cs src\Common.cs || exit /b 1
"%CSC%" /nologo /optimize /target:winexe /out:WoT-Garage-Booster.exe /resource:load_timer.wotmod,load_timer.wotmod src\Booster.cs src\Times.cs src\Common.cs || exit /b 1
