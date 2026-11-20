#!/usr/bin/env python3
"""Index the private runtime once at build time, avoiding startup source scans."""

import argparse
import hashlib
import json
from pathlib import Path


def generate(root, output):
    records = []
    for path in root.rglob('*'):
        if path.is_symlink():
            raise ValueError(f'Runtime links are not supported: {path.relative_to(root)}')
        if not path.is_file():
            continue
        relative = path.relative_to(root).as_posix()
        if relative.split('/')[0].lower() in {'mods', 'saves', 'checkpoints', 'modlibrary'}:
            raise ValueError(f'Player data must not be bundled into the runtime: {relative}')
        with path.open('rb') as stream:
            checksum = hashlib.file_digest(stream, 'sha256').hexdigest()
        records.append({'path': relative, 'bytes': path.stat().st_size, 'sha256': checksum})
    records.sort(key=lambda x: x['path'].encode('utf-16-be'))
    identity = hashlib.sha256()
    for entry in records:
        identity.update(f"{entry['path']}\0{entry['bytes']}\0{entry['sha256']}\n".encode('utf-8'))
    data = json.dumps({'format': 'starduo-runtime-v1', 'id': identity.hexdigest(), 'files': records}, separators=(',', ':')) + '\n'
    output.parent.mkdir(parents=True, exist_ok=True)
    if not output.exists() or output.read_text() != data:
        temporary = output.with_suffix('.json.writing')
        temporary.write_text(data)
        temporary.replace(output)
    print(json.dumps({'runtimeIndexFiles': len(records), 'runtimeIndexId': identity.hexdigest()}))


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', type=Path, required=True)
    parser.add_argument('--output', type=Path, required=True)
    args = parser.parse_args()
    generate(args.runtime, args.output)
