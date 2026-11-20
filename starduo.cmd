@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--desktop" goto desktop
if not exist "%~dp0tools\StarDuo.Builder.exe" (
    echo Extract the StarDuo Windows x64 kit and run its starduo.cmd. See README.md for the kit recipe. 1>&2
    exit /b 2
)
"%~dp0tools\StarDuo.Builder.exe" %*
exit /b %errorlevel%

:desktop
if exist "%~dp0desktop\python\python.exe" goto offlineDesktop
if not exist "%~dp0desktop\bootstrap.cmd" exit /b 2
"%~dp0desktop\bootstrap.cmd" %*

:offlineDesktop
"%~dp0desktop\python\python.exe" -I -B "%~dp0desktop\pack.py" %*
exit /b %errorlevel%
