@echo off
setlocal
rem Use only the two CPU speech models and local commands.
set "PSModulePath="
pushd "%~dp0"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0tools\Start-Local.ps1" -SpeechOnly -Bilingual -Demo
set "AirPilotResult=%errorlevel%"
popd
if not "%AirPilotResult%"=="0" pause
exit /b %AirPilotResult%
