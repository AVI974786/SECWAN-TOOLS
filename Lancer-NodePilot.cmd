@echo off
setlocal
dotnet "%~dp0NodePilot.dll"
if errorlevel 1 pause
