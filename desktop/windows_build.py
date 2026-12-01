"""Build the Windows desktop game directly from the source checkout."""
import argparse
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile

ROOT=Path(__file__).resolve().parents[1]
sys.path[:0]=[str(ROOT),str(ROOT/'scripts')]
from desktop.pack import package
from desktop_build import compile_host
from public_inputs import fetch, unzip


def main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--desktop',action='store_true',required=True)
    parser.add_argument('game',type=Path)
    parser.add_argument('-o','--output',type=Path)
    args=parser.parse_args()
    game=args.game.resolve()
    if not (game/'Stardew Valley.dll').is_file():parser.error('Choose the Windows Steam game directory.')
    cache=Path(os.environ['LOCALAPPDATA'])/'StarDuo/Builder'
    version = (ROOT/'VERSION').read_text().strip()
    output=(args.output or ROOT/'output'/f'Stardew-{version}-Windows-x64.zip').resolve()
    if output.exists() or output.suffix.lower()!='.zip' or output.is_relative_to(game) or output.is_relative_to(cache):
        parser.error('Choose a new ZIP output path outside Steam and the builder cache.')
    cache.mkdir(parents=True,exist_ok=True)
    output.parent.mkdir(parents=True,exist_ok=True)
    installed=shutil.which('dotnet')
    if installed and subprocess.run([installed,'--version'],capture_output=True,text=True).stdout.strip()=='10.0.404':
        dotnet=Path(installed)
    else:
        sdk=cache/'sdk-win-x64-10.0.404'
        dotnet=sdk/'dotnet.exe'
        if not dotnet.is_file():
            with tempfile.TemporaryDirectory(dir=cache) as tmp:
                unpacked=Path(tmp)/'sdk'
                unzip(fetch('sdk-win-x64',cache/'downloads'),unpacked,prefix=False)
                try:unpacked.rename(sdk)
                except FileExistsError:
                    if not dotnet.is_file():raise
    with tempfile.TemporaryDirectory(prefix='.starduo-',dir=output.parent) as folder:
        work=Path(folder)
        env={**os.environ,'STARDUO_BUILD_LOG':str(cache/'last-desktop-build.log'),'DOTNET_ROOT':str(dotnet.parent),
             'DOTNET_CLI_HOME':str(cache/'dotnet-home'),'NUGET_PACKAGES':str(cache/'packages'),
             'DOTNET_CLI_TELEMETRY_OPTOUT':'1','DOTNET_NOLOGO':'1','DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE':'true'}
        print('Building the Windows desktop game and iPhone companion adapter...',flush=True)
        host=compile_host('windows',game,work/'host',dotnet,env,cache)
        archive=package('windows',game,game/'Content',host,work,json.loads((ROOT/'desktop/steam.json').read_text()),
                        json.loads((ROOT/'packaging/windows-steam.json').read_text()),python=work/'host/python')
        archive.rename(output)
    print(output)


if __name__=='__main__':
    try:main()
    except (ValueError,OSError,subprocess.CalledProcessError) as error:sys.exit('Desktop build failed: '+str(error))
