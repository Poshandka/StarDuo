"""Build a universal standalone macOS front end from the tracked, public recipe."""
import argparse
import ast
import json
import hashlib
from pathlib import Path
import plistlib
import shutil
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
GUI = ROOT / 'packaging/mac-builder'


def include_recipe(destination):
    # Copy working tree bytes, not a possibly older version of a tracked file from HEAD.
    # A distribution may only be assembled in a reviewed source checkout.
    paths = subprocess.check_output(['git', 'ls-files', '-z'], cwd=ROOT).decode().split('\0')
    # The runner imports this exact public module before the first build, including
    # when testing an uncommitted change in a reviewed checkout.
    paths = set(paths) | {'AssemblyPreparation/PortableTileDispatch.cs', 'scripts/mac_environment.py', 'scripts/mac_offline_kit.py', 'packaging/mac-steam.json'}
    omitted = {'tests', 'docs', 'RELEASES'}
    formats = {'.cs', '.csproj', '.h', '.m', '.mm', '.c', '.swift', '.inc', '.json', '.plist',
               '.txt', '.md', '.py', '.props', '.cmd', '.patch'}
    with zipfile.ZipFile(destination, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        for name in sorted(filter(None, paths)):
            relative = Path(name)
            if (relative.parts[0] in omitted or name.startswith(('packaging/mac-builder/', 'packaging/windows-gui/', 'packaging/builder-art/'))
                    or name in {'.gitignore', 'scripts/build_mac_builder.py'}):
                continue
            path = ROOT / relative
            if (path.is_symlink() or not path.is_file() or path.resolve() != path or
                    (path.suffix not in formats and path.name not in {'LICENSE','VERSION','APP_BUILD'})):
                raise ValueError('Review public distribution input: ' + name)
            archive.write(path, name)
        if 'starduo.py' not in archive.namelist():
            raise ValueError('Build in a Git checkout of StarDuo.')


def build(output, offline=None):
    if output.exists() or output.suffix != '.app':
        raise ValueError('Choose a new .app path.')
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as work:
        work = Path(work)
        app = work / output.name
        resources = app / 'Contents/Resources'
        executables = app / 'Contents/MacOS'
        resources.mkdir(parents=True)
        executables.mkdir()
        include_recipe(resources / 'Source.zip')
        (resources / 'Art').mkdir()
        for image in sorted((ROOT/'packaging/builder-art').glob('*.png')):
            shutil.copyfile(image, resources / 'Art' / image.name)
        shutil.copyfile(GUI / 'runner.py', resources / 'runner.py')
        shutil.copyfile(ROOT/'packaging/dependencies.json', resources/'dependencies.json')
        for notice in ('LICENSE', 'LICENSES.txt'):
            shutil.copyfile(ROOT / notice, resources / notice)
        game_hash = next(ast.literal_eval(line.value) for line in ast.parse((ROOT/'build_full_ipa.py').read_text()).body
                         if isinstance(line, ast.Assign) and getattr(line.targets[0], 'id', None) == 'SUPPORTED_SHA256')
        info = dict(CFBundleName='StarDuo Builder', CFBundleDisplayName='StarDuo 打包助手',
                    CFBundleExecutable='StarDuoBuilder', CFBundleIdentifier='org.starduo.builder.mac',
                    CFBundleVersion=(ROOT/'APP_BUILD').read_text().strip(), CFBundlePackageType='APPL',
                    CFBundleShortVersionString=(ROOT/'VERSION').read_text().strip(), LSMinimumSystemVersion='15.0',
                    CFBundleIconFile='Builder.icns', NSHighResolutionCapable=True, SteamSHA256=game_hash,
                    CFBundleDevelopmentRegion='zh_CN', NSRemovableVolumesUsageDescription='读取你选择的 Steam 游戏文件并在本机生成安装包。')
        if offline:
            index = (offline/'index.json').read_bytes()
            hashes = json.loads(index)
            if set(hashes) != {'common','x86_64','arm64'}:
                raise ValueError('Incomplete universal offline kit.')
            directory = resources/'Offline'
            directory.mkdir()
            for name,expected in hashes.items():
                archive=offline/(name+'.tar.xz')
                with archive.open('rb') as source:
                    if hashlib.file_digest(source, 'sha256').hexdigest() != expected:
                        raise ValueError('Offline archive hash mismatch: '+name)
                shutil.copyfile(archive,directory/archive.name)
            (directory/'index.json').write_bytes(index)
            info['OfflineKitIndexSHA256'] = hashlib.sha256(index).hexdigest()
            shutil.copyfile(GUI/'offline.py', resources/'offline.py')
        (app / 'Contents/Info.plist').write_bytes(plistlib.dumps(info))
        icons = work / 'Builder.iconset'
        icons.mkdir()
        subprocess.run(['xcrun', 'swift', GUI / 'Icon.swift', icons], check=True)
        subprocess.run(['iconutil', '-c', 'icns', icons, '-o', resources / 'Builder.icns'], check=True)
        archs = ['arm64', 'x86_64']
        for arch in archs:
            subprocess.run(['xcrun', 'swiftc', '-parse-as-library', '-swift-version', '5', '-O',
                            '-target', arch+'-apple-macos15.0', '-file-prefix-map', str(ROOT)+'=/src',
                            GUI/'Environment.swift', GUI/'OfflineKit.swift', GUI/'Builder.swift', '-o', work/arch], check=True)
        subprocess.run(['xcrun', 'lipo', '-create', *(work/a for a in archs), '-output',
                        executables/'StarDuoBuilder'], check=True)
        subprocess.run(['codesign', '--force', '--sign', '-', '--timestamp=none', app], check=True)
        subprocess.run(['codesign', '--verify', '--strict', '--deep', app], check=True)
        app.rename(output)
    print(output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--offline-kit', type=Path, help='Resources generated by scripts/mac_offline_kit.py')
    args = parser.parse_args()
    build(args.output.absolute(),args.offline_kit)
