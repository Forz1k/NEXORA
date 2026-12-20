@echo off
setlocal DisableDelayedExpansion
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoLogo -NoProfile -File "%~dp0Run-Video-QA.ps1"
set "NEXORA_QA_RESULT=%ERRORLEVEL%"
echo.
echo QA exit code: %NEXORA_QA_RESULT%
pause
exit /b %NEXORA_QA_RESULT%
