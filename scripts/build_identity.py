"""Bind iOS templates to build inputs. No Git or network required for an offline build."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import plistlib
import re
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
STAMP = 'StarDuoBuild.json'
ORIENTATIONS = frozenset('UIInterfaceOrientation' + s for s in (
    'Portrait', 'PortraitUpsideDown', 'LandscapeLeft', 'LandscapeRight'))
# No README, generated binaries, build output, local paths, Steam or Git metadata.
# The same inputs must give the same ID in a checkout and a GitHub source ZIP.
FOLDERS = ('AssemblyPreparation', 'GameApiInspect', 'ModManagement', 'NativeUI', 'PcCoreHost',
           'Mobile', 'PortableBuilder', 'StarDuo.ModLibrary', 'StarDuo.ModRuntime', 'TextCopy.Ios', 'Vendor',
           'desktop', 'packaging', 'patches', 'scripts')
INPUTS = {'.py', '.cmd', '.cs', '.csproj', '.props', '.targets', '.swift', '.m', '.mm', '.h', '.c',
          '.ttf', '.sh', '.xml', '.inc', '.json', '.plist', '.patch', '.txt', '.ico', '.png', '.html', '.mjs'}


def source_id(root=ROOT):
    files = [root/'VERSION', root/'APP_BUILD', root/'Directory.Build.props', root/'starduo.cmd',
             *root.glob('*.py')]
    for folder in FOLDERS:
        for base, dirs, names in os.walk(root/folder):
            dirs[:] = [d for d in dirs if d not in ('bin', 'obj', '__pycache__') and not d.startswith('.')]
            files.extend(Path(base)/n for n in names if not n.startswith('.') and Path(n).suffix in INPUTS)
    digest = hashlib.sha256()
    for path in sorted(files, key=lambda p: p.relative_to(root).as_posix()):
        if path.is_symlink():
            raise ValueError('Unexpected link in build inputs: ' + path.name)
        data = path.read_bytes()
        if path.suffix not in ('.ico', '.png', '.ttf'):
            data = data.replace(b'\r\n', b'\n')
        digest.update(path.relative_to(root).as_posix().encode() + b'\0' + hashlib.sha256(data).digest())
    return digest.hexdigest()


def release(root=ROOT):
    return dict(version=(root/'VERSION').read_text().strip(), build=(root/'APP_BUILD').read_text().strip(),
                sourceId=source_id(root))


def clean_commit(root=ROOT):
    if not (root/'.git').exists():
        return None
    def git(*args):
        return subprocess.check_output(['git', *args], cwd=root, stderr=subprocess.DEVNULL, timeout=20).strip()
    try:
        ref = git('rev-parse', '--verify', 'HEAD')
        if re.fullmatch(rb'[a-f0-9]{40}', ref) and not git('status', '--porcelain', '--untracked-files=normal'):
            return ref.decode('ascii')
    except (OSError, subprocess.SubprocessError):
        pass
    return None


def build_stamp(method):
    return dict(**release(), method=method, commit=clean_commit())


def validate_identity(stamp, method, expected=None):
    target = expected or release()
    if (not isinstance(stamp, dict) or stamp.get('method') != method
            or any(stamp.get(k) != target[k] for k in ('version','build','sourceId'))
            or (stamp.get('commit') is not None and not re.fullmatch('[0-9a-f]{40}', str(stamp['commit'])))):
        raise ValueError('Source, release or build mismatch. Rebuild the template from this checkout.')


def validate_info(info, expected):
    if (info.get('DTPlatformName') != 'iphoneos' or info.get('UIDeviceFamily') != [1, 2]
            or info.get('CFBundleShortVersionString') != expected['version']
            or info.get('CFBundleVersion') != expected['build']):
        raise ValueError('Expected the matching universal iPhone/iPad build.')
    base = 'UISupportedInterfaceOrientations'
    for key in (base, base+'~ipad', base+'-iphoneos', base+'-iphoneos~ipad'):
        if key != base and key not in info:
            continue
        orientations = info.get(key)
        if not isinstance(orientations, list) or len(orientations) != 4 or set(orientations) != ORIENTATIONS:
            raise ValueError(key + ' must include both landscape orientations, portrait and portrait upside down.')


def validate_ipa(path, expected, method):
    with zipfile.ZipFile(path) as archive:
        plists = [n for n in archive.namelist() if re.fullmatch(r'Payload/[^/]+\.app/Info\.plist', n)]
        if len(plists) != 1:
            raise ValueError('Expected one iOS app in the IPA.')
        stamp = plists[0][:-len('Info.plist')] + STAMP
        if archive.namelist().count(stamp) != 1:
            raise ValueError('Missing or duplicate build identity.')
        validate_info(plistlib.loads(archive.read(plists[0])), expected)
        recorded = json.loads(archive.read(stamp))
        validate_identity(recorded, method, expected)
        return recorded
