@echo off
rem Runs Giten Megami Tensei through the built-in PC-98 translation layer (pc98\). Builds it on first run.
cd /d "%~dp0"
set "EXE=pc98\bin\Release\net10.0\pc98.exe"
if not exist "%EXE%" (
  dotnet build pc98 -c Release || (pause & exit /b 1)
)
start "" "%EXE%" "%~dp0."
