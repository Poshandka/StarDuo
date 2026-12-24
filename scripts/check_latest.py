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
from scripts.build_identity import clean_commit, release, validate_identity, validate_ipa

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


def latest_release(expected, root=ROOT):
    # Only trust pins in the clean checkout already matched against GitHub main.
    # Resolve the public release directly without a GitHub token or a REST API quota.
    url = f'https://github.com/{REPO}/releases/'
    request = urllib.request.Request(url+'latest', method='HEAD', headers={'User-Agent':'StarDuo-Build-Check'})
    with urllib.request.urlopen(request, timeout=30) as response:
        if response.url != url+'tag/v'+expected['version']:
            raise ValueError('GitHub has no matching latest public release. Do not substitute an older installer.')
    pins = json.loads((root/'RELEASES'/(expected['version']+'.json')).read_bytes())
    if pins.get('buildIdentity') != expected:
        raise ValueError('Published installer pins do not match this source. A new template is required.')
    return pins


def verify_installer(path, expected, published):
    if path.suffix.lower() not in ('.zip', '.dmg'):
        raise ValueError('Expected a Windows ZIP or Mac DMG.')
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
    parser.add_argument('--ipa', type=Path, help='Check the actual IPA before or after signing')
    parser.add_argument('--method', choices=['mac-offline','mac-source','windows-offline'])
    args = parser.parse_args()
    if bool(args.ipa) != bool(args.method):
        parser.error('Pass --ipa and --method together.')
    try:
        commit = require_latest()
        expected = release()
        if args.installer:
            verify_installer(args.installer, expected, latest_release(expected))
        packaged = validate_ipa(args.ipa, expected, args.method) if args.ipa else None
        print(json.dumps(dict(**expected, commit=commit, installerChecked=bool(args.installer), ipa=packaged)))
    except (KeyError, OSError, ValueError, subprocess.SubprocessError, zipfile.BadZipFile) as error:
        sys.exit(f'GitHub check failed. Build stopped. {error}')
