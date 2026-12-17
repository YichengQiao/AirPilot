@echo off
setlocal
rem Windows PowerShell must discover its own modules even when called from pwsh.
set "PSModulePath="
pushd "%~dp0"
set "AirPilotSpeech="
if exist "%~dp0.build\sense\ready" if exist "%~dp0.build\whisper\ggml-base.en.bin" (
    where.exe uv.exe >nul 2>nul && set "AirPilotSpeech=-Bilingual"
)
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -File "%~dp0tools\Start-Local.ps1" -Vision -Demo %AirPilotSpeech%
set "AirPilotResult=%errorlevel%"
popd
if not "%AirPilotResult%"=="0" pause
exit /b %AirPilotResult%
