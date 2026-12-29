#!/usr/bin/env python3
"""Package a locally built device app with all game assets in one unsigned IPA."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import tempfile
import zipfile


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def local_prefixes(paths):
    roots = sorted({str(Path(p).resolve()).rstrip(os.sep) + os.sep for p in paths}, key=len)
    unique = []
    for path in roots:
        if len(Path(path).parts) > 1 and not any(path.startswith(existing) for existing in unique):
            unique.append(path)
    return tuple(path.encode(encoding) for path in unique for encoding in ('utf-8', 'utf-16le', 'utf-16be'))


def checked_member(stream, prefixes, name):
    checksum = hashlib.sha256()
    overlap = max((len(item) for item in prefixes), default=1) - 1
    tail = b''
    while chunk := stream.read(1024 * 1024):
        checksum.update(chunk)
        window = tail + chunk
        if any(item in window for item in prefixes):
            raise ValueError(f'Local machine path found in {name}; the IPA has not been exported')
        tail = window[-overlap:] if overlap else b''
    return checksum.hexdigest()


def package(app, output, work, *, local_paths=(), update_core_sha256=None, standalone=False):
    app, output, work = app.resolve(), output.resolve(), work.resolve()
    caches = [value for key in ('STARDUO_BUILD_CACHE', 'NUGET_PACKAGES', 'DOTNET_CLI_HOME') if (value := os.environ.get(key))]
    prefixes = local_prefixes([Path.home(), app, work, *local_paths, *caches])
    if output.exists():
        raise FileExistsError(f'Refusing to replace an existing package: {output}')
    if output.suffix != '.ipa':
        raise ValueError('The output must be an .ipa file')
    info = plistlib.loads((app / 'Info.plist').read_bytes())
    from scripts.build_identity import STAMP, release, validate_identity, validate_info, validate_ipa
    expected_build = release()
    validate_info(info, expected_build)
    validate_identity(json.loads((app/STAMP).read_bytes()), 'mac-source', expected_build)
    manifest_path = app / 'StarDuoFullPackage.json'
    update_only = update_core_sha256 is not None
    if standalone:
        from Mobile.build import validate
        if update_only or json.loads((app/STAMP).read_bytes()).get('resources') != 'on-device':
            raise ValueError('Inconsistent standalone identity')
        validate(app)
        records = []
    elif update_only:
        if manifest_path.exists() or (app / 'GameRuntime/Content').exists():
            raise ValueError('The update must contain only the runtime and app')
        records = []
        prepared_sha256 = update_core_sha256
    else:
        manifest = json.loads(manifest_path.read_text())
        if manifest.get('format') != 'starduo-full-ipa' or manifest.get('resourcesSeparate') is not False:
            raise ValueError('The full-package input manifest is missing or invalid')
        records = manifest['contentFiles']
        prepared_sha256 = manifest['preparedGameSHA256']
    prefix = f'Payload/{app.name}/'
    fixtures = ('StarDuo.Validation', 'StarDuo.SettingsFixture', 'StarDuo.CompatibilityFixture',
                'StarDuo.Diagnostics.', 'StarDuo.LanValidation')
    if any(any(token in file.name for token in fixtures) for file in app.rglob('*')):
        raise ValueError('A test fixture must not be included in a deliverable')
    if not standalone and digest(app / 'GameRuntime/Stardew Valley.dll') != prepared_sha256:
        raise ValueError('The runtime core differs from the freshly prepared game')
    expected = {record['path']: record for record in records}
    actual = {p.relative_to(app / 'GameRuntime').as_posix()
              for p in (app / 'GameRuntime/Content').rglob('*') if p.is_file()}
    if set(expected) != actual or (not (standalone or update_only) and 'Content/Maps/Farm.xnb' not in expected):
        raise ValueError('Game resources do not match the selected IPA format')
    work.mkdir(parents=True, exist_ok=True)
    output.parent.mkdir(parents=True, exist_ok=True)
    native_magic = {bytes.fromhex(value) for value in ('cffaedfe', 'feedfacf', 'cafebabe', 'bebafeca')}
    with tempfile.TemporaryDirectory(prefix='full-package-', dir=work) as directory:
        stage = Path(directory)
        copied = stage / 'Payload' / app.name
        shutil.copytree(app, copied)
        native = []
        for file in copied.rglob('*'):
            if file.is_file():
                with file.open('rb') as stream:
                    is_native = stream.read(4) in native_magic
                if is_native:
                    subprocess.run(['codesign', '--remove-signature', str(file)], check=True, capture_output=True)
                    native.append(file.relative_to(copied).as_posix())
        for signature in copied.rglob('_CodeSignature'):
            if signature.is_dir():
                shutil.rmtree(signature)
        for provision in copied.rglob('embedded.mobileprovision'):
            provision.unlink()
        executable = copied / info['CFBundleExecutable']
        architecture = subprocess.check_output(['lipo', '-archs', str(executable)], text=True).strip()
        build = subprocess.check_output(['vtool', '-show-build', str(executable)], text=True)
        if architecture != 'arm64' or 'platform IOS' not in build or 'IOSSIMULATOR' in build:
            raise ValueError('The executable must target arm64 physical iOS devices')
        entries = {}
        temporary = stage / 'complete.ipa'
        with zipfile.ZipFile(temporary, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
            for file in sorted(copied.rglob('*')):
                if not file.is_file():
                    continue
                name = file.relative_to(stage).as_posix()
                entries[name] = digest(file)
                if name.startswith(prefix + 'GameRuntime/Content/'):
                    record = expected[name[len(prefix + 'GameRuntime/'):]]
                    if record['bytes'] != file.stat().st_size or record['sha256'] != entries[name]:
                        raise ValueError(f'Resource verification failed: {name}')
                archive.write(file, name)
        validate_ipa(temporary, expected_build, 'mac-source')
        with zipfile.ZipFile(temporary) as archive:
            if set(archive.namelist()) != set(entries):
                raise ValueError('The IPA file list is incomplete')
            for name, checksum in entries.items():
                with archive.open(name) as stream:
                    if checked_member(stream, prefixes, name) != checksum:
                        raise ValueError(f'Packaged file verification failed: {name}')
        # Keep the final rename on the output volume, with no partial .ipa exposed.
        pending = output.with_suffix('.ipa.writing')
        if pending.exists():
            raise FileExistsError(pending)
        try:
            with temporary.open('rb') as source, pending.open('xb') as target:
                shutil.copyfileobj(source, target, 1024 * 1024)
            os.replace(pending, output)
        finally:
            pending.unlink(missing_ok=True)
    report = {
        'ipa': str(output), 'bytes': output.stat().st_size, 'sha256': digest(output),
        'bundleIdentifier': info['CFBundleIdentifier'], 'displayName': info.get('CFBundleDisplayName', info.get('CFBundleName')),
        'bundleName': info.get('CFBundleName'), 'version': info['CFBundleShortVersionString'],
        'build': info['CFBundleVersion'], 'minimumOS': info['MinimumOSVersion'],
        'families': info['UIDeviceFamily'], 'architecture': architecture, 'platform': 'iphoneos',
        'unsigned': True, 'localPathScanPassed': True, 'resourcesSeparate': update_only or standalone, 'requiresResourceImport': update_only, 'onDevice': standalone,
        'contentFileCount': len(records), 'contentBytes': sum(r['bytes'] for r in records),
        'nativeBinaries': native, 'verifiedArchiveFiles': len(entries),
        'physicalDeviceTested': False,
    }
    output.with_suffix('.verification.json').write_text(json.dumps(report, indent=2) + '\n')
    return report


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--app', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    parser.add_argument('--work-dir', type=Path, required=True)
    args = parser.parse_args()
    print(json.dumps(package(args.app, args.output, args.work_dir), indent=2))
