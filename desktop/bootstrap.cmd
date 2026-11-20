@echo off
setlocal DisableDelayedExpansion
set "STARDUO_PINS=%~dp0..\packaging\dependencies.json"
set "STARDUO_BUILDER=%LOCALAPPDATA%\StarDuo\Builder"

rem Read the pinned Python release from the same manifest as the Mac builder.
for /f "tokens=1,2" %%I in ('powershell.exe -NoLogo -NoProfile -NonInteractive -Command "$p=(ConvertFrom-Json -InputObject ([IO.File]::ReadAllText($env:STARDUO_PINS))).'python-windows'; Write-Output ($p[0]+' '+$p[1])"') do (
    set "STARDUO_PY_URL=%%I"
    set "STARDUO_PY_SHA=%%J"
)
if not defined STARDUO_PY_SHA exit /b 1
set "STARDUO_PY_DIR=%STARDUO_BUILDER%\python-%STARDUO_PY_SHA%"
if exist "%STARDUO_PY_DIR%\python.exe" goto run
if not exist "%STARDUO_BUILDER%\" mkdir "%STARDUO_BUILDER%"
set "STARDUO_STAGE=%STARDUO_BUILDER%\setup-%RANDOM%-%RANDOM%-%RANDOM%"
mkdir "%STARDUO_STAGE%" || exit /b 1
set "STARDUO_DOWNLOAD=%STARDUO_STAGE%\python.zip"
curl.exe -q --fail --location --silent --show-error --retry 3 --proto "=https" --proto-redir "=https" --output "%STARDUO_DOWNLOAD%" "%STARDUO_PY_URL%" || goto failed
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "if ((Get-FileHash -Algorithm SHA256 -LiteralPath $env:STARDUO_DOWNLOAD).Hash -ne $env:STARDUO_PY_SHA){exit 1}" || goto failed
mkdir "%STARDUO_STAGE%\runtime" || goto failed
tar.exe -xf "%STARDUO_DOWNLOAD%" -C "%STARDUO_STAGE%\runtime" || goto failed
powershell.exe -NoLogo -NoProfile -NonInteractive -Command "try {[IO.Directory]::Move((Join-Path $env:STARDUO_STAGE 'runtime'),$env:STARDUO_PY_DIR)} catch {if (-not [IO.File]::Exists((Join-Path $env:STARDUO_PY_DIR 'python.exe'))){exit 1}}" || goto failed
rmdir /s /q "%STARDUO_STAGE%"

:run
"%STARDUO_PY_DIR%\python.exe" -I -B "%~dp0windows_build.py" %*
exit /b %errorlevel%

:failed
echo Could not prepare the verified Python runtime. 1>&2
rmdir /s /q "%STARDUO_STAGE%"
exit /b 1
