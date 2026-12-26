"""Fetch pinned public dependencies. This module takes no path to a Steam library."""
from concurrent.futures import ThreadPoolExecutor
import hashlib
import json
from pathlib import Path
import shutil
import subprocess
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PINS = json.loads((ROOT / 'packaging/dependencies.json').read_text())
FRAMEWORK_PINS = {key.removeprefix('framework-'): key for key in PINS if key.startswith('framework-')}
FRAMEWORK_IDS = {
    'cp': 'Pathoschild.ContentPatcher',
    'spacecore': 'spacechase0.SpaceCore',
    'gmcm': 'spacechase0.GenericModConfigMenu',
}
IPA_INPUTS = ('ui', 'monogame', 'stb-read', 'stb-write', 'nvorbis', 'smapi', 'harmony',
              'angle', 'xnb', 'lz4-lz4.c', 'lz4-lz4.h', 'lz4-LICENSE')
MAC_INPUTS = ('smapi-desktop', 'ui')
FRAMEWORK_NOTICES = ('ContentPatcher.txt', 'SpacechaseFrameworks.txt')
for entry in json.loads((ROOT/'Vendor/lz4/source.json').read_text())['files']:
    PINS['lz4-'+entry['file']] = (entry['source'], entry['sha256'])


def parse_frameworks(value):
    if value == 'none':
        return ()
    keys = value.split(',')
    if len(keys) != len(set(keys)) or any(k not in FRAMEWORK_IDS for k in keys):
        raise ValueError('Expected cp,spacecore,gmcm (any subset, no duplicates) or none.')
    return tuple(keys)


def sha256(file):
    with file.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def verified_download(name, file):
    expected = PINS[name][1]
    if not file.is_file() or file.is_symlink():
        return False
    with file.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha512' if len(expected) == 128 else 'sha256').hexdigest() == expected


def fetch(name, cache):
    url, expected = PINS[name]
    cache.mkdir(parents=True, exist_ok=True)
    local = cache / expected
    if verified_download(name, local):
        return local
    print(f'Downloading {name}', flush=True)
    with tempfile.NamedTemporaryFile(dir=cache, delete=False) as partial:
        scratch = Path(partial.name)
    try:
        subprocess.run(['curl', '-q', '--fail', '--location', '--silent', '--show-error', '--retry', '3',
                        '--connect-timeout', '20', '--max-time', '600', '--proto', '=https',
                        '--proto-redir', '=https', '--output', str(scratch), url], check=True)
        if not verified_download(name, scratch):
            raise ValueError(f'{name}: checksum mismatch')
        scratch.replace(local)
        return local
    finally:
        scratch.unlink(missing_ok=True)


def fetch_all(names, cache):
    with ThreadPoolExecutor(max_workers=4) as pool:
        return dict(zip(names, pool.map(lambda name: fetch(name, cache), names)))


def stage_framework_mods(runtime, cache, *, include_archives=True, frameworks=None):
    archives = runtime/'FrameworkMods'
    notices = runtime/'ThirdPartyNotices'
    notices.mkdir(parents=True, exist_ok=True)
    for name in FRAMEWORK_NOTICES:
        shutil.copyfile(ROOT/'licenses'/name, notices/name)
    if not include_archives:
        return
    # The build has a fresh staging directory. Cache contents never imply selection.
    ids = list(FRAMEWORK_PINS) if frameworks is None else [FRAMEWORK_IDS[k] for k in frameworks]
    if ids:
        archives.mkdir(parents=True, exist_ok=True)
        downloads = fetch_all([FRAMEWORK_PINS[mod_id] for mod_id in ids], cache)
        for mod_id in ids:
            shutil.copyfile(downloads[FRAMEWORK_PINS[mod_id]], archives/(mod_id+'.zip'))


def stage_mod_support(runtime, source):
    """Opt-in local resources for a private iOS build. Never fetch or copy the rest of this directory."""
    files = {
        'FurnitureFramework.3.3.0.zip': '6ec59790e38de26e37abb75753baf4b4ef373ad1655c160f42c758e0d06eef00',
        'Craftables/content.json': 'd8a2577f0cab21d589cdbe095a1d74d34b29090975728d445b11b8349d54a9e2',
        'Craftables/Craftables.png': 'dd18ae2956d7b3012279cae4dcd1db2ac4cd4a66e794d303b82bbfb5adae27c3',
        'Craftables/Statue_Black.png': 'e1d7fb398740a18f8f9c0cbd7882c96f23055f6cb54015c19a0dbb145e167137',
        'Craftables/Statue_White.png': '1979bab2b62ce7861b7f26dabea68a0d6d54d80a92c94d88f24b9c375cc33c17',
    }
    if source.is_symlink() or (source/'Craftables').is_symlink():
        raise ValueError('Use local support files, not links.')
    for name, expected in files.items():
        path = source/name
        if path.is_symlink() or not path.is_file() or sha256(path) != expected:
            raise ValueError('Missing or unexpected local support file: ' + name)
    for name, expected in files.items():
        dest = runtime/'OptionalModSupport'/name
        dest.parent.mkdir(parents=True, exist_ok=True)
        shutil.copyfile(source/name, dest)
        if sha256(dest) != expected:
            raise ValueError('Changed local support file: ' + name)


def unzip(source, target, *, prefix=True, keep=None):
    target.mkdir(parents=True, exist_ok=True)
    selected = set(keep) if keep is not None else None
    found = set()
    with zipfile.ZipFile(source) as archive:
        for item in archive.infolist():
            parts = item.filename.rstrip('/').split('/')
            if any(p in ('','.','..') or '\\' in p or ':' in p for p in parts):
                raise ValueError('Unexpected path in dependency archive')
            name = '/'.join(parts[1:] if prefix else parts)
            if item.is_dir() or not name or (selected is not None and name not in selected):
                continue
            if (item.external_attr >> 16) & 0o170000 == 0o120000:
                raise ValueError('Unexpected symlink in dependency archive')
            path = target / name
            path.parent.mkdir(parents=True, exist_ok=True)
            with archive.open(item) as inp, path.open('xb') as out:
                shutil.copyfileobj(inp, out, 1024 * 1024)
            if item.external_attr >> 16 & 0o111:
                path.chmod(0o755)
            found.add(name)
    if selected is not None and found != selected:
        raise ValueError(f'Missing public source files: {sorted(selected - found)}')


def untar_tool(source, target):
    with tarfile.open(source, 'r:gz') as archive:
        archive.extractall(target, filter='data')
