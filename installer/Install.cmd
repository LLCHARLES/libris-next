@echo off
setlocal
title Libris Installer
echo Libris installer - close Altium Designer before continuing.
set "libris_ps1=%~dp0installer\Install.ps1"
if not exist "%libris_ps1%" set "libris_ps1=%~dp0Install.ps1"
"%SystemRoot%\System32\WindowsPowerShell\v1.0\powershell.exe" -NoProfile -STA -ExecutionPolicy Bypass -File "%libris_ps1%" %*
set "libris_exit=%errorlevel%"
if not "%libris_exit%"=="0" echo.
if not "%libris_exit%"=="0" echo INSTALL FAILED ^(exit %libris_exit%^). Read the error above; do not copy files by hand.
if "%libris_exit%"=="0" echo.
if "%libris_exit%"=="0" echo Install finished. Start Altium Designer and open the Libris panel from Panels.
pause
exit /b %libris_exit%
