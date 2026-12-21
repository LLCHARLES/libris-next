@echo off
setlocal
title Libris Uninstaller
echo Libris uninstaller - close Altium Designer before continuing.
echo Your data in Documents\Libris and %%LOCALAPPDATA%%\Libris is kept.
set "libris_ps1=%~dp0installer\Uninstall.ps1"
if not exist "%libris_ps1%" set "libris_ps1=%~dp0Uninstall.ps1"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "%libris_ps1%" %*
set "libris_exit=%errorlevel%"
if not "%libris_exit%"=="0" echo.
if not "%libris_exit%"=="0" echo UNINSTALL FAILED ^(exit %libris_exit%^). Read the error above.
pause
exit /b %libris_exit%
