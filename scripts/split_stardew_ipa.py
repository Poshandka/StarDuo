#!/usr/bin/env python3
"""Split a locally built, unsigned StarDuo IPA into resource and update packages."""
# SPDX-License-Identifier: GPL-3.0-or-later
import argparse
from copy import copy
from pathlib import Path
import plistlib
import re
import shutil
import stat
import sys
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'dm/ios/tools'))
from persistent_resources import PREFIX, index_ipa, persistent, safe

TITLE = '0100E65002BB8000'
# The resource store has always keyed this Switch update by its iOS display
# version. Changing the string would invalidate an otherwise identical set.
RESOURCE_VERSION = '1.6.15'
MARKER = 'Content/XACT/Wave Bank.xwb'
INFO = PREFIX + 'Info.plist'
CATALOG = PREFIX + 'dm/stardew-wiki.json'
MANIFEST = PREFIX + 'dm/resource-files.plist'
REQUIREMENTS = PREFIX + 'dm/resource-set.plist'


def copy_entry(source, original, archive, data=None):
    # ZipFile mutates the destination entry's offsets and flags; keep the
    # original intact for reading and for the second output archive.
    entry = copy(original)
    if data is not None:
        archive.writestr(entry, data)
    elif entry.is_dir():
        archive.writestr(entry, b'')
    else:
        with source.open(original) as reader, archive.open(entry, 'w', force_zip64=original.file_size >= 2**31) as writer:
            shutil.copyfileobj(reader, writer, 1 << 20)


def split_ipa(ipa, output, build):
    output = output.resolve()
    if output.exists() or output.is_relative_to(ROOT):
        raise ValueError('Choose a new output directory outside the source tree.')
    if not re.fullmatch(r'[0-9]+(?:\.[0-9]+){0,2}', build):
        raise ValueError('Expected a numeric application build with at most three components.')
    output.parent.mkdir(parents=True, exist_ok=True)
    header = (ROOT / 'dm/gfx/nvn/dmsh_chain.h').read_text()
    chain = next(line.split('"')[1] for line in header.splitlines() if line.startswith('#define DMSH_CHAIN "'))
    with zipfile.ZipFile(ipa) as source, tempfile.TemporaryDirectory(dir=output.parent) as scratch:
        pending = Path(scratch) / 'packages'
        pending.mkdir()
        entries, names = [], set()
        for entry in source.infolist():
            if entry.is_dir() and entry.filename in ('Payload/', PREFIX):
                continue
            path = entry.filename.removeprefix(PREFIX).rstrip('/')
            if (not entry.filename.startswith(PREFIX) or not safe(path) or path in names
                    or stat.S_ISLNK(entry.external_attr >> 16)):
                raise ValueError('Unexpected, duplicate or unsafe entry in the IPA.')
            if path in ('embedded.mobileprovision', 'CodeResources') or path.split('/')[0] == '_CodeSignature':
                raise ValueError('Use the unsigned output of build_ipa_from_nsp.py.')
            names.add(path)
            entries.append(entry)
        if not {'Info.plist', 'romfs/' + MARKER, CATALOG.removeprefix(PREFIX)} <= names:
            raise ValueError('Build a complete StarDuo IPA with DM_STARDEW_WIKI before splitting.')
        if any(x.removeprefix(PREFIX) in names for x in (MANIFEST, REQUIREMENTS)):
            raise ValueError('This IPA already contains a persistent resource description.')

        info = plistlib.loads(source.read(INFO))
        if info.get('CFBundleShortVersionString') != RESOURCE_VERSION:
            raise ValueError('StarDuo 1.0 expects the 1.6.15.13 Switch game (app version 1.6.15).')
        if info.get('CFBundleExecutable') not in names:
            raise ValueError('The IPA does not contain its declared executable.')
        info['CFBundleVersion'] = build
        plist = plistlib.dumps(info, fmt=plistlib.FMT_BINARY)
        metadata = Path(scratch) / 'metadata'
        requirements = index_ipa(ipa, metadata, TITLE, RESOURCE_VERSION, chain, MARKER)

        for variant in ('Resources', 'Update'):
            path = pending / f'StarDuo-{variant}.ipa'
            with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
                for original in entries:
                    rel = original.filename.removeprefix(PREFIX)
                    if variant == 'Update' and persistent(rel.rstrip('/') + '/'):
                        continue
                    copy_entry(source, original, archive, plist if original.filename == INFO else None)
                archive.write(metadata / 'resource-set.plist', REQUIREMENTS)
                if variant == 'Resources':
                    archive.write(metadata / 'resource-files.plist', MANIFEST)
        pending.rename(output)
    return requirements['id']


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('ipa', type=Path, help='complete unsigned IPA with the generated offline catalog')
    parser.add_argument('--output', type=Path, required=True, help='new output directory outside the repository')
    parser.add_argument('--build', default=(ROOT / 'APP_BUILD').read_text().strip(), help='application build number')
    args = parser.parse_args()
    identity = split_ipa(args.ipa, args.output, args.build)
    print(f'Wrote resource and update IPAs for resource set {identity}.')


if __name__ == '__main__':
    main()
