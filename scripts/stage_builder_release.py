"""Stage only the Mac DMG and Windows ZIP for a GitHub release. Never upload."""
import argparse
import hashlib
from pathlib import Path
import plistlib
import shutil
import subprocess
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts.build_mac_dmg import APP, mounted, verify_bundle
from scripts.windows_kit import verify_template
from scripts.check_latest import verify_windows
from scripts.build_identity import release


def stage(mac, windows, destination):
    version = (ROOT / 'VERSION').read_text().strip()
    build = (ROOT / 'APP_BUILD').read_text().strip()
    names = (f'StarDuo-{version}-Mac-Universal.dmg', f'StarDuo-{version}-Windows-x64.zip')
    if destination.exists() or destination.is_symlink():
        raise FileExistsError('Choose a new staging directory outside the source tree.')
    if destination.resolve().is_relative_to(ROOT):
        raise ValueError('Keep release assets outside the source tree.')
    for package, name in zip((mac, windows), names):
        if package.name != name or package.is_symlink() or not package.is_file():
            raise ValueError('Expected a regular file named ' + name)

    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as tmp:
        work = Path(tmp)
        assets = work / 'assets'
        assets.mkdir()
        for package in (mac, windows):
            target = assets / package.name
            if package.stat().st_dev != work.stat().st_dev or subprocess.run(
                    ['/bin/cp', '-c', package, target], capture_output=True).returncode:
                shutil.copyfile(package, target)
            target.chmod(0o644)

        image, kit = [assets / name for name in names]
        current = release()
        with zipfile.ZipFile(kit) as z:
            verify_windows(z, current)
            if (z.read('VERSION').decode().strip() != version or 'StarDuo Builder.exe' not in z.namelist()
                    or z.testzip() is not None):
                raise ValueError('Expected the complete matching Windows builder.')
            template = work / 'ios-host.zip'
            with z.open('ios-host.zip') as data, template.open('xb') as output:
                shutil.copyfileobj(data, output)
            verify_template(template, [work, windows])

        subprocess.run(['/usr/bin/hdiutil', 'verify', image], check=True, stdout=subprocess.DEVNULL)
        with mounted(image, writable=False) as volume:
            app = volume / APP
            verify_bundle(app)
            info = plistlib.loads((app / 'Contents/Info.plist').read_bytes())
            if (info['CFBundleIdentifier'] != 'org.starduo.builder.mac' or info['CFBundleVersion'] != build
                    or info['CFBundleShortVersionString'] != version or info.get('StarDuoSourceId') != current['sourceId']):
                raise ValueError('Expected the matching Mac builder.')

        if set(assets.iterdir()) != {image, kit}:
            raise ValueError('Unexpected release files.')
        for package in (image, kit):
            with package.open('rb') as data:
                print(hashlib.file_digest(data, 'sha256').hexdigest(), package.name)
        assets.rename(destination)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ('mac_dmg', 'windows_zip', 'new_directory'):
        parser.add_argument(arg, type=Path)
    args = parser.parse_args()
    stage(args.mac_dmg.absolute(), args.windows_zip.absolute(), args.new_directory.absolute())
