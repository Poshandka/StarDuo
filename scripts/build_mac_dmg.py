"""Make the drag-install image for a signed, public StarDuo Builder.app."""
import argparse
from contextlib import contextmanager
import hashlib
import os
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from scripts.build_mac_builder import GUI, ROOT, release_file, verify_bundle
from scripts.mac_installer_view import finder_view

VOLUME = 'StarDuo 打包助手 ' + (ROOT/'VERSION').read_text().strip()
APP = 'StarDuo Builder.app'
GUIDE = '首次打开指引.pdf'


def run(*args):
    return subprocess.run(args, check=True, stdout=subprocess.PIPE).stdout


@contextmanager
def mounted(image, *, writable):
    expected = Path('/Volumes')/VOLUME
    if expected.exists() or expected.is_symlink():
        raise FileExistsError('Eject the existing StarDuo installer before building.')
    result = plistlib.loads(run('/usr/bin/hdiutil', 'attach', '-plist', '-nobrowse',
                                '-noautoopen', '-readwrite' if writable else '-readonly', image))
    mounts = [entry for entry in result['system-entities'] if 'mount-point' in entry]
    if len(mounts) != 1:
        raise ValueError('Expected a single HFS+ installer volume.')
    disk = mounts[0]
    try:
        volume = Path(disk['mount-point'])
        if volume != expected or not volume.is_mount() or disk.get('volume-kind') != 'hfs':
            raise ValueError('Unexpected installer mount.')
        yield volume
    finally:
        run('/usr/bin/hdiutil', 'detach', disk['dev-entry'])


def populate(app, volume, art):
    run('/usr/bin/ditto', '--norsrc', '--noextattr', '--noacl', app, volume/APP)
    (volume/'Applications').symlink_to('/Applications')
    run('/bin/chmod', '-h', '755', volume/'Applications')
    (volume/'.background').mkdir()
    (volume/'.background').chmod(0o755)
    shutil.copyfile(art/'Farm.tiff', volume/'.background/Farm.tiff')
    # The PDF's custom Finder icon lives in its resource fork.
    run('/usr/bin/ditto', '--rsrc', '--noacl', art/GUIDE, volume/GUIDE)
    run('xcrun', 'SetFile', '-a', 'E', volume/GUIDE)
    shutil.copyfile(app/'Contents/Resources/Builder.icns', volume/'.VolumeIcon.icns')
    (volume/'.DS_Store').write_bytes(finder_view(volume))
    for path in [GUIDE, '.background/Farm.tiff', '.VolumeIcon.icns', '.DS_Store']:
        (volume/path).chmod(0o644)
    run('xcrun', 'SetFile', '-a', 'C', volume)


def verify_image(volume, art):
    verify_bundle(volume/APP)
    if os.readlink(volume/'Applications') != '/Applications':
        raise ValueError('Invalid Applications link.')
    if (volume/'.DS_Store').read_bytes() != finder_view(volume):
        raise ValueError('Installer icon positions or background changed.')
    if b'com.apple.ResourceFork' not in run('/usr/bin/xattr', volume/GUIDE).splitlines():
        raise ValueError('Missing guide book icon.')
    for source, path in [(art/GUIDE, volume/GUIDE), (art/'Farm.tiff', volume/'.background/Farm.tiff')]:
        if source.read_bytes() != path.read_bytes():
            raise ValueError('Incomplete installer artwork or guide.')
    if not (volume/'.VolumeIcon.icns').is_file():
        raise ValueError('Missing disk icon.')
    expected = {APP, GUIDE, 'Applications', '.background', '.DS_Store', '.VolumeIcon.icns'}
    if {p.name for p in volume.iterdir()} != expected:
        raise ValueError('Unexpected installer contents.')


def build_dmg(app, target):
    if app.name != APP or app.is_symlink() or not app.is_dir():
        raise ValueError('Select the complete ' + APP)
    verify_bundle(app)
    info = plistlib.loads((app/'Contents/Info.plist').read_bytes())
    version = (ROOT/'VERSION').read_text().strip()
    if (info['CFBundleIdentifier'] != 'org.starduo.builder.mac'
            or info['CFBundleVersion'] != (ROOT/'APP_BUILD').read_text().strip()
            or info['CFBundleShortVersionString'] != version):
        raise ValueError('Build the matching universal Mac assistant first.')
    binary = app/'Contents/MacOS/StarDuoBuilder'
    if set(run('xcrun', 'lipo', '-archs', binary).split()) != {b'x86_64', b'arm64'}:
        raise ValueError('Both Intel and Apple silicon executables are required.')
    with release_file(app, target, '.dmg') as dmg:
        stage = dmg.parent
        art = stage/'art'
        art.mkdir()
        run('xcrun', 'swift', GUI/'InstallerArt.swift', ROOT/'packaging/builder-art', art, version)
        run('/usr/bin/tiffutil', '-cathidpicheck', art/'Install.png', art/'Install@2x.png',
            '-out', art/'Farm.tiff')
        image = stage/'Install-work.dmg'
        size = sum(p.stat().st_size for p in app.rglob('*') if p.is_file()) // (1024**2) + 96
        run('/usr/bin/hdiutil', 'create', '-size', f'{size}m', '-layout', 'SPUD',
            '-volname', VOLUME, '-fs', 'HFS+', '-nospotlight', image)
        with mounted(image, writable=True) as volume:
            populate(app, volume, art)
        run('/usr/bin/hdiutil', 'convert', image, '-format', 'UDZO', '-o', dmg)
        run('/usr/bin/hdiutil', 'verify', dmg)
        with mounted(dmg, writable=False) as volume:
            verify_image(volume, art)
            # Test dragging to a fresh location without touching /Applications.
            copied = stage/'copied'/APP
            run('/usr/bin/ditto', volume/APP, copied)
            verify_bundle(copied)
            for file in [binary, app/'Contents/Info.plist']:
                with file.open('rb') as src, (copied/file.relative_to(app)).open('rb') as dst:
                    if hashlib.file_digest(src, 'sha256').digest() != hashlib.file_digest(dst, 'sha256').digest():
                        raise ValueError('The copy differs from the signed input.')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('app', type=Path)
    parser.add_argument('output', type=Path)
    args = parser.parse_args()
    build_dmg(args.app.absolute(), args.output.absolute())
