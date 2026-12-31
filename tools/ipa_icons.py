"""Synchronize only the four home-screen PNGs of a staged unsigned standalone IPA."""
from copy import copy
import os
from pathlib import Path
import plistlib
import struct
import tempfile
import zipfile

from Mobile.build import BUNDLE
from scripts.build_identity import validate_ipa
from scripts.game_icons import PNG, SIZES

APP = 'Payload/PcCoreHost.app/'


def read_icons(path, stamp, method):
    identity = validate_ipa(path, stamp, method)
    with zipfile.ZipFile(path) as package:
        names = package.namelist()
        if len(set(n.casefold() for n in names)) != len(names):
            raise ValueError('Duplicate IPA entries')
        info = plistlib.loads(package.read(APP+'Info.plist'))
        if method == 'mac-source':
            if identity.get('resources') != 'on-device' or info.get('CFBundleIdentifier') != BUNDLE:
                raise ValueError('Expected the standalone app')
            if any('_CodeSignature/' in n or n.endswith('.mobileprovision') for n in names):
                raise ValueError('Synchronize icons before signing')
        if APP+'Assets.car' in names:
            raise ValueError('Use the PNG-only release staging package, not the source asset catalog')
        for suffix, expected in [('', ['AppIcon60x60']), ('~ipad', ['AppIcon60x60', 'AppIcon76x76', 'AppIcon83.5x83.5'])]:
            primary = info['CFBundleIcons'+suffix]['CFBundlePrimaryIcon']
            if 'CFBundleIconName' in primary or primary.get('CFBundleIconFiles') != expected:
                raise ValueError('Unexpected primary icon declaration for '+(suffix or 'iPhone'))
        icons = {}
        for size, name in SIZES.items():
            key = APP+name
            if key not in names or package.getinfo(key).file_size > 256*1024:
                raise ValueError('Missing or oversized icon: '+name)
            icon = package.read(key)
            header = PNG + struct.pack('>I4sIIBBBBB', 13, b'IHDR', size, size, 8, 2, 0, 0, 0)
            if not icon.startswith(header) or not icon.endswith(bytes.fromhex('0000000049454e44ae426082')):
                raise ValueError('Invalid RGB icon: '+name)
            icons[key] = icon
        return icons


def sync_icons(client, mac, windows, output, stamp):
    icons = read_icons(mac, stamp, 'mac-offline')
    if icons != read_icons(windows, stamp, 'windows-offline'):
        raise ValueError('Mac and Windows icons differ. Use matching Steam artwork or the same AppIcon.png.')
    previous = read_icons(client, stamp, 'mac-source')
    if output is None:
        if previous != icons:
            raise ValueError('Standalone icons differ from the builder IPAs')
        return
    if output.suffix.lower() != '.ipa' or output.resolve().is_relative_to(Path(__file__).resolve().parents[1]):
        raise ValueError('Choose a new IPA outside the repository')
    # Stage privately. Never extract either game IPA or copy any of its other entries.
    with tempfile.TemporaryDirectory(dir=output.parent) as temp:
        candidate = Path(temp)/'client.ipa'
        with zipfile.ZipFile(client) as source:
            with zipfile.ZipFile(candidate, 'x') as target:
                for entry in source.infolist():
                    name = entry.filename
                    target.writestr(copy(entry), icons[name] if name in icons else source.read(entry))
            with zipfile.ZipFile(candidate) as result:
                if result.namelist() != source.namelist() or any(
                    result.getinfo(n).external_attr != source.getinfo(n).external_attr or
                    result.read(n) != (icons[n] if n in icons else source.read(n)) for n in source.namelist()
                ):
                    raise ValueError('Unexpected change outside the four icon files')
        if read_icons(candidate, stamp, 'mac-source') != icons:
            raise ValueError('Standalone icon verification failed')
        os.link(candidate, output)  # Publish the complete file without overwriting an existing path.
