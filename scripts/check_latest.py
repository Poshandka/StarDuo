"""Opt-in online preflight for automated builds. Never read the selected Steam game."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import sys
import urllib.request
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts.build_identity import clean_commit, release, validate_identity

REPO = 'Poshandka/StarDuo'


def require_latest(root=ROOT):
    current = clean_commit(root)
    if not current:
        raise ValueError('Use a clean Git clone of StarDuo. Leave local changes in their original folder.')
    result = subprocess.check_output(
        ['git','ls-remote','--exit-code',f'https://github.com/{REPO}.git','refs/heads/main'],
        cwd=root, timeout=30, text=True)
    if result.split() != [current, 'refs/heads/main']:
        raise ValueError('The checkout differs from GitHub main. Use a fresh clone, not a cached checkout.')
    return current


def verify_installer(path, expected, published):
    tag = 'v'+expected['version']
    suffix = 'Windows-x64.zip' if path.suffix.lower()=='.zip' else 'Mac-Universal.dmg'
    name = f'StarDuo-{expected["version"]}-{suffix}'
    assets = [a for a in published['assets'] if a['name'] == name]
    if published['tag_name'] != tag or len(assets) != 1 or published.get('draft') or published.get('prerelease'):
        raise ValueError('The latest public release does not match main. Do not use an older kit.')
    with path.open('rb') as stream:
        if 'sha256:'+hashlib.file_digest(stream, 'sha256').hexdigest() != assets[0].get('digest'):
            raise ValueError('Installer does not match the SHA-256 published by GitHub.')
    if suffix.endswith('.zip'):
        with zipfile.ZipFile(path) as kit:
            verify_windows(kit, expected)


def verify_windows(kit, expected):
    if kit.read('VERSION').decode().strip() != expected['version']:
        raise ValueError('Windows kit version mismatch.')
    validate_identity(json.loads(kit.read('local/StarDuoBuild.json')), 'template', expected)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--installer', type=Path, help='Compare a fresh Windows ZIP or Mac DMG with GitHub Releases')
    args = parser.parse_args()
    try:
        commit = require_latest()
        expected = release()
        if args.installer:
            request = urllib.request.Request(f'https://api.github.com/repos/{REPO}/releases/latest',
                                            headers={'User-Agent':'StarDuo-Build-Check'})
            with urllib.request.urlopen(request, timeout=30) as response:
                verify_installer(args.installer, expected, json.load(response))
        print(json.dumps(dict(**expected, commit=commit, installerChecked=bool(args.installer))))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError, zipfile.BadZipFile) as error:
        sys.exit(f'GitHub check failed. Build stopped. {error}')
