"""Build a universal standalone macOS front end from the tracked, public recipe."""
import argparse
import ast
import base64
from contextlib import contextmanager
import html
import json
import hashlib
from pathlib import Path
import plistlib
import shutil
import stat
import sys
import tarfile
import subprocess
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
GUI = ROOT / 'packaging/mac-builder'


def bundle_paths(app):
    """Only the finished public app is normalized. Never follow links out of it."""
    for path in (app, *sorted(app.rglob('*'))):
        if path.is_symlink() or not (path.is_file() or path.is_dir()):
            raise ValueError('Unexpected entry in the Mac application: ' + str(path))
        executable = path == app/'Contents/MacOS/StarDuoBuilder'
        yield path, 0o755 if path.is_dir() or executable else 0o644


def normalize_modes(app):
    for path, mode in bundle_paths(app):
        path.chmod(mode)


def verify_bundle(app):
    for path, mode in bundle_paths(app):
        if stat.S_IMODE(path.stat().st_mode) != mode:
            raise ValueError('Unexpected distribution permissions: ' + str(path))
    subprocess.run(['codesign', '--verify', '--strict', '--deep', '--all-architectures', app], check=True)


@contextmanager
def release_file(app, target, suffix):
    """Produce a single distribution file and its matching external checks."""
    if target.suffix != suffix or any(c in target.name for c in '\r\n\\'):
        raise ValueError('Choose a new ' + suffix + ' file.')
    if target.resolve().is_relative_to(app.resolve()):
        raise ValueError('Keep release files outside the signed application.')
    checksum = target.with_suffix(suffix + '.sha256')
    guide = target.with_suffix('.dmg.verify.html' if suffix == '.dmg' else '.verify.html')
    outputs = (target, checksum, guide)
    if any(p.exists() or p.is_symlink() for p in outputs):
        raise FileExistsError('Use a new output path for the installer, checksum and verification guide.')
    target.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=target.parent) as temp:
        stage = Path(temp)
        archive = stage/target.name
        yield archive
        with archive.open('rb') as stream:
            digest = hashlib.file_digest(stream, 'sha256').hexdigest()
        (stage/checksum.name).write_text(f'{digest}  {target.name}\n', encoding='utf-8')
        template = (GUI/'verify.html').read_text(encoding='utf-8')
        artwork = (ROOT/'packaging/builder-art/farm.png').read_bytes()
        step = ('校验通过后，双击 DMG。将左侧助手拖到右侧「应用程序」文件夹，等待拷贝完成，'
                '推出磁盘，再从「应用程序」启动助手。安装窗口中的书本可打开详细指引。'
                if suffix == '.dmg' else
                '校验通过后，将 ZIP 解压到新的可写文件夹。保留整个 <b>StarDuo Builder.app</b>，双击打开。')
        page = (template.replace('@@FARM@@', base64.b64encode(artwork).decode('ascii'))
                .replace('@@KIND@@', suffix[1:].upper()).replace('@@EXT@@', suffix)
                .replace('@@INSTALL@@', step)
                .replace('@@VERSION@@', html.escape((ROOT/'VERSION').read_text().strip()))
                .replace('@@BUILD@@', html.escape((ROOT/'APP_BUILD').read_text().strip()))
                .replace('@@SHA256@@', digest).replace('@@BYTES@@', str(archive.stat().st_size))
                .replace('@@FILENAME@@', html.escape(target.name)))
        (stage/guide.name).write_text(page, encoding='utf-8')
        for path in outputs:
            source = stage/path.name
            source.chmod(0o644)
            source.rename(path)
    print(f'{target}\nSHA-256: {digest}\n{guide}')


def export_archive(app, target):
    with release_file(app, target, '.zip') as archive:
        with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED) as z:
            for path, _ in bundle_paths(app):
                z.write(path, path.relative_to(app.parent),
                        compress_type=zipfile.ZIP_STORED if path.suffix == '.xz' else zipfile.ZIP_DEFLATED)
        # Test how the Mac extractor restores the actual distribution file.
        unpacked = archive.parent/'unpacked'
        subprocess.run(['/usr/bin/ditto', '-x', '-k', archive, unpacked], check=True)
        verify_bundle(unpacked/app.name)


def include_recipe(destination):
    # The GUI uses only the offline adapter. Keep its exact input allowlist
    # in offline.py so an assistant never needs a second copy of the source tree.
    recipe = next(ast.literal_eval(node.value) for node in ast.parse((GUI/'offline.py').read_text()).body
                  if isinstance(node, ast.Assign) and getattr(node.targets[0], 'id', None) == 'RECIPE')
    with zipfile.ZipFile(destination, 'x', zipfile.ZIP_DEFLATED) as archive:
        for name in recipe:
            path = ROOT / name
            if not path.is_file() or path.resolve() != path or not path.is_relative_to(ROOT):
                raise ValueError('Invalid offline adapter input: ' + name)
            archive.write(path, name)


def build(output, offline):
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
        shutil.copyfile(GUI / 'naming.py', resources / 'naming.py')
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
        sys.path.insert(0, str(ROOT))
        from scripts.build_identity import STAMP, validate_identity
        identity = json.loads((offline/STAMP).read_bytes())
        validate_identity(identity, 'template')
        with tarfile.open(offline/'common.tar.xz', mode='r|xz') as bundle:
            for entry in bundle:
                if entry.name == 'local/'+STAMP and entry.isfile() and entry.size < 4096:
                    if json.load(bundle.extractfile(entry)) != identity:
                        raise ValueError('Offline build identity mismatch.')
                    break
            else:
                raise ValueError('Missing offline build identity.')
        info['StarDuoSourceId'] = identity['sourceId']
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
        for helper in ('pc_mods.py', 'pc_saves.py'):
            shutil.copyfile(ROOT/'scripts'/helper, resources/helper)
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
                            GUI/'Environment.swift', GUI/'OfflineKit.swift', GUI/'BuilderUpdate.swift', GUI/'PCMods.swift', GUI/'Builder.swift', '-o', work/arch], check=True)
        subprocess.run(['xcrun', 'lipo', '-create', *(work/a for a in archs), '-output',
                        executables/'StarDuoBuilder'], check=True)
        normalize_modes(app)
        subprocess.run(['codesign', '--force', '--sign', '-', '--timestamp=none', app], check=True)
        # codesign creates _CodeSignature using the caller's umask.
        normalize_modes(app)
        verify_bundle(app)
        app.rename(output)
    print(output)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('output', type=Path)
    parser.add_argument('--offline-kit', required=True, type=Path, help='Resources generated by scripts/mac_offline_kit.py')
    parser.add_argument('--archive', type=Path, help='Also create a verified ZIP, .zip.sha256 and .verify.html.')
    args = parser.parse_args()
    build(args.output.absolute(),args.offline_kit)
    if args.archive:
        export_archive(args.output.absolute(), args.archive.absolute())
