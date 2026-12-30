@echo off
setlocal EnableExtensions DisableDelayedExpansion
rem Resolve once before pushd changes the meaning of a relative script path.
set "kit=%~dp0"
set "csc=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
if not exist "%kit%tools\StarDuoGui.cs" goto missing
if not exist "%kit%tools\PcMods.cs" goto missing
if not exist "%kit%tools\pc_mods.py" goto missing
if not exist "%kit%tools\pc_saves.py" goto missing
if not exist "%kit%tools\SteamContent.cs" goto missing
if not exist "%kit%tools\SteamContent.txt" goto missing
if not exist "%kit%tools\KitRepair.cs" goto missing
if not exist "%kit%tools\BuilderUpdate.cs" goto missing
if not exist "%csc%" goto missing
set "compression=System.IO.Compression.dll"
for /d %%d in ("%SystemRoot%\Microsoft.NET\assembly\GAC_MSIL\System.IO.Compression\v4.0_*") do if exist "%%~fd\System.IO.Compression.dll" set "compression=%%~fd\System.IO.Compression.dll"
set "icon="
if exist "%kit%tools\art\Builder.ico" set icon=/win32icon:"%kit%tools\art\Builder.ico"
pushd "%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319" || goto missing
"%csc%" /noconfig /nologo /target:winexe %icon% /platform:x64 /optimize+ /codepage:65001 /r:System.dll,System.Core.dll,System.Drawing.dll,System.Windows.Forms.dll,System.Runtime.Serialization.dll,System.Xml.dll /r:"%compression%" /resource:"%kit%tools\SteamContent.txt",StarDuo.SteamContent /out:"%kit%StarDuo Builder.exe" "%kit%tools\StarDuoGui.cs" "%kit%tools\PcMods.cs" "%kit%tools\SteamContent.cs" "%kit%tools\KitRepair.cs" "%kit%tools\BuilderUpdate.cs"
if errorlevel 1 goto failed
popd
start "" "%kit%StarDuo Builder.exe"
exit /b 0

:failed
popd
echo Could not build StarDuo Builder. Close it if running and extract the kit to a writable folder.
pause
exit /b 1

:missing
echo Please use the extracted x64 kit with tools\StarDuoGui.cs and Windows .NET Framework 4.x.
pause
exit /b 2
