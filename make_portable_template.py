#!/usr/bin/env python3
"""Create an unsigned host template without user game assemblies or Content."""

import argparse
import json
import plistlib
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import zipfile

from package_full_ipa import digest
from scripts.build_identity import STAMP, release, validate_identity, validate_info

ROOT = Path(__file__).resolve().parent


USER_ASSEMBLIES = {'stardew valley.dll', 'stardewvalley.gamedata.dll', 'bmfont.dll', 'galaxycsharp.dll',
    'lidgren.network.dll', 'steamworks.net.dll', 'system.data.hashfunction.core.dll',
    'system.data.hashfunction.interfaces.dll', 'system.data.hashfunction.xxhash.dll', 'xtile.dll'}
FIXTURES = ('StarDuo.Validation', 'StarDuo.SettingsFixture', 'StarDuo.CompatibilityFixture',
            'StarDuo.Diagnostics.', 'StarDuo.LanValidation')
MAGIC = {bytes.fromhex(x) for x in ['cffaedfe', 'feedfacf', 'cafebabe', 'bebafeca']}


def validate_portable_tiles(app):
    # The CLR can load this assembly without resolving LoadLayers. Catch an
    # accidental source-host MemberRef even when the manifest hashes match.
    tmx = app/'GameRuntime/smapi-internal/TMXTile.dll'
    if not tmx.is_file() or b'__StarDuo_PrepareTmxIdentity\x00' in tmx.read_bytes():
        raise ValueError('Missing or incompatible portable TMXTile loader')


def player_generated(name):
    lower = Path(name).name.casefold()
    return (lower in {'assets.car', 'stardew-wiki.json', 'starduo.gamexmlserializers.dll'}
            or lower.startswith('appicon') and lower.endswith('.png'))


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--app', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--work-dir', type=Path, required=True)
    args = parser.parse_args()
    if args.output.exists():
        raise FileExistsError(args.output)
    modules = []
    for file in args.app.glob('*.aotdata.*'):
        dependencies = re.findall(rb'([A-Za-z0-9_. -]+)\x00([0-9A-F-]{36})\x00', file.read_bytes())
        names = [name.decode() for name, guid in dependencies]
        if any(name.casefold() + '.dll' in USER_ASSEMBLIES or name == 'PcCoreHost' for name in names):
            raise ValueError('A native module still depends on the game or interpreted adapter: ' + file.name)
        modules.append({'module': file.name, 'dependencies': names})
    if not modules or any('Stardew' in m['module'] or 'PcCoreHost.' in m['module'] for m in modules):
        raise ValueError('Compile PortablePcHost=true before exporting a template')
    args.work_dir.mkdir(parents=True, exist_ok=True)
    args.output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(prefix='portable-host-', dir=args.work_dir) as directory:
        stage = Path(directory)
        app = stage / 'Payload' / args.app.name
        shutil.copytree(args.app, app)
        # Windows creates the artwork, wiki and XML readers from its own Steam input.
        plist = app / 'Info.plist'
        info = plistlib.loads(plist.read_bytes())
        expected_build = release()
        validate_info(info, expected_build)
        identity = json.loads((app/STAMP).read_bytes())
        validate_identity(identity, 'template', expected_build)
        for key in ('CFBundleIcons', 'CFBundleIcons~ipad'):
            primary = info[key]['CFBundlePrimaryIcon']
            primary.pop('CFBundleIconName', None)
            if key.endswith('~ipad'):
                primary['CFBundleIconFiles'] = ['AppIcon60x60', 'AppIcon76x76', 'AppIcon83.5x83.5']
        plist.write_bytes(plistlib.dumps(info, fmt=plistlib.FMT_BINARY))
        validate_portable_tiles(app)
        removed = []
        # Every file is classified before exporting, including duplicate root
        # copies produced by managed references. The full user seed is private.
        for path in sorted(app.rglob('*'), reverse=True):
            if not path.is_file():
                continue
            relative = path.relative_to(app).as_posix()
            if ('optionalmodsupport' in {part.casefold() for part in path.relative_to(app).parts}
                    or player_generated(relative) or path.name.casefold() in USER_ASSEMBLIES or '/Content/' in '/' + relative
                    or relative.startswith(('GameRuntime/SourceSymbols/', 'FrameworkMods/'))
                    or path.name in ('CompiledCore.json', 'GameRuntimeManifest.json', 'StarDuoFullPackage.json', 'StarDuoResourceEdition.json', 'ModSeed.zip', 'ModSeed-GMCM.zip')
                    or any(name in relative for name in FIXTURES)):
                removed.append(relative)
                path.unlink()
        for path in sorted(app.rglob('*'), reverse=True):
            if path.is_dir() and not any(path.iterdir()):
                path.rmdir()
        for file in app.rglob('*'):
            if file.is_file():
                with file.open('rb') as stream:
                    native = stream.read(4) in MAGIC
                if native:
                    subprocess.run(['codesign', '--remove-signature', str(file)], check=True, capture_output=True)
        for signature in app.rglob('_CodeSignature'):
            if signature.is_dir(): shutil.rmtree(signature)
        for provision in app.rglob('embedded.mobileprovision'): provision.unlink()
        records = []
        temporary = stage / 'template.zip'
        with zipfile.ZipFile(temporary, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
            for file in sorted(app.rglob('*')):
                if file.is_file():
                    name = file.relative_to(stage).as_posix()
                    info = zipfile.ZipInfo.from_file(file, name)
                    records.append({'path': name, 'bytes': file.stat().st_size, 'sha256': digest(file),
                                    'externalAttributes': info.external_attr if info.external_attr < 2**31 else info.external_attr - 2**32})
                    archive.write(file, name)
            windows = json.loads((ROOT/'packaging/windows-steam.json').read_text())['assemblies']['Stardew Valley.dll']
            metadata = {'buildIdentity': identity, 'format': 'starduo-portable-host-v2', 'appPrefix': 'Payload/' + app.name + '/',
                'supportedOriginalSHA256': [windows],
                'preparePlantableRule': b'OriginalBodyAttribute' in (args.app / 'StardewValley.GameData.dll').read_bytes(),
                'prepareTileDraw': b'OriginalBodyAttribute' in (app / 'MonoGame.Framework.dll').read_bytes(),
                'gameAotIncluded': False, 'originalGameAssembliesIncluded': False, 'gameContentIncluded': False,
                'nativeModules': modules, 'files': records,
                'brandingIncluded': (app / 'Assets.car').exists()}
            archive.writestr('starduo-template.json', json.dumps(metadata, indent=2))
        with zipfile.ZipFile(temporary) as archive:
            assert archive.testzip() is None
            for entry in records:
                assert not any(name in entry['path'] for name in FIXTURES)
                assert Path(entry['path']).name.casefold() not in USER_ASSEMBLIES
                with archive.open(entry['path']) as stream:
                    import hashlib
                    assert hashlib.file_digest(stream, 'sha256').hexdigest() == entry['sha256']
        shutil.copyfile(temporary, args.output)
    report = {'template': str(args.output), 'bytes': args.output.stat().st_size, 'sha256': digest(args.output),
              'removedUserFiles': len(removed), 'nativeModules': modules,
              'originalGameAssembliesIncluded': False, 'gameContentIncluded': False, 'gameAotIncluded': False,
              'brandingIncluded': metadata['brandingIncluded'], 'publicRedistributionAuditComplete': False}
    args.output.with_suffix('.verification.json').write_text(json.dumps(report, indent=2) + '\n')
    print(json.dumps(report, indent=2))


if __name__ == '__main__':
    main()
