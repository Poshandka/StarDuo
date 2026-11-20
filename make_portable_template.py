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


USER_ASSEMBLIES = {'stardew valley.dll', 'stardewvalley.gamedata.dll', 'bmfont.dll', 'galaxycsharp.dll',
    'lidgren.network.dll', 'steamworks.net.dll', 'system.data.hashfunction.core.dll',
    'system.data.hashfunction.interfaces.dll', 'system.data.hashfunction.xxhash.dll', 'xtile.dll'}
FIXTURES = ('StarDuo.Validation', 'StarDuo.SettingsFixture', 'StarDuo.CompatibilityFixture',
            'StarDuo.Diagnostics.', 'StarDuo.LanValidation')
MAGIC = {bytes.fromhex(x) for x in ['cffaedfe', 'feedfacf', 'cafebabe', 'bebafeca']}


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
        removed = []
        # Every file is classified before exporting, including duplicate root
        # copies produced by managed references. The full user seed is private.
        for path in sorted(app.rglob('*'), reverse=True):
            if not path.is_file():
                continue
            relative = path.relative_to(app).as_posix()
            if (path.name.casefold() in USER_ASSEMBLIES or '/Content/' in '/' + relative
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
            info = plistlib.loads((app / 'Info.plist').read_bytes())
            supported = ['8937c582cad1c1127017944778c4102467bf299aea44869491f28ab0ec84cd73']
            if (info.get('CFBundleShortVersionString') == '2.0' and info.get('CFBundleVersion') in ('140', '141', '142', '143', '144')
                    and (app / 'GameRuntime/StarDuo.GameXmlSerializers.dll').is_file()):
                supported.append('7f1e5b8e58d2758b78570ba771bbeb03d33522f62188bf6c32edf0cf626deaee')
            metadata = {'format': 'starduo-portable-host-v1', 'appPrefix': 'Payload/' + app.name + '/',
                'supportedOriginalSHA256': supported,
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
