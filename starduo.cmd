@echo off
setlocal DisableDelayedExpansion
if /i "%~1"=="--desktop" goto desktop
set "builder=%~dp0tools\StarDuo.Builder.exe"
for /f "tokens=1,3" %%U in ('%SystemRoot%\System32\reg.exe query "HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion" /v CurrentBuildNumber 2^>nul') do (
    if /i "%%U"=="CurrentBuildNumber" if %%V LSS 22000 if exist "%~dp0tools\StarDuo.Builder.Win10.exe" set "builder=%~dp0tools\StarDuo.Builder.Win10.exe"
)
if not exist "%builder%" (
    echo Extract the StarDuo Windows x64 kit and run its starduo.cmd. See README.md for the kit recipe. 1>&2
    exit /b 2
)
if exist "%~dp0starduo.py" (
    echo Keep the Windows ZIP in a fresh directory separate from the source checkout. 1>&2
    exit /b 2
)
"%builder%" --check-kit || exit /b 2
"%builder%" %*
exit /b %errorlevel%

:desktop
if exist "%~dp0desktop\python\python.exe" goto offlineDesktop
if not exist "%~dp0desktop\bootstrap.cmd" exit /b 2
"%~dp0desktop\bootstrap.cmd" %*

:offlineDesktop
"%~dp0desktop\python\python.exe" -I -B "%~dp0desktop\pack.py" %*
exit /b %errorlevel%
