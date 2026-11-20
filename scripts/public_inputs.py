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
for entry in json.loads((ROOT/'Vendor/lz4/source.json').read_text())['files']:
    PINS['lz4-'+entry['file']] = (entry['source'], entry['sha256'])


def sha256(file):
    with file.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def fetch(name, cache):
    url, expected = PINS[name]
    cache.mkdir(parents=True, exist_ok=True)
    local = cache / expected
    def verified(file):
        with file.open('rb') as stream:
            return hashlib.file_digest(stream, 'sha512' if len(expected)==128 else 'sha256').hexdigest()==expected
    if local.is_file() and verified(local):
        return local
    print(f'Downloading {name}', flush=True)
    with tempfile.NamedTemporaryFile(dir=cache, delete=False) as partial:
        scratch = Path(partial.name)
    try:
        subprocess.run(['curl', '-q', '--fail', '--location', '--silent', '--show-error', '--retry', '3',
                        '--connect-timeout', '20', '--max-time', '600', '--proto', '=https',
                        '--proto-redir', '=https', '--output', str(scratch), url], check=True)
        if not verified(scratch):
            raise ValueError(f'{name}: checksum mismatch')
        scratch.replace(local)
        return local
    finally:
        scratch.unlink(missing_ok=True)


def fetch_all(names, cache):
    with ThreadPoolExecutor(max_workers=4) as pool:
        return dict(zip(names, pool.map(lambda name: fetch(name, cache), names)))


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
