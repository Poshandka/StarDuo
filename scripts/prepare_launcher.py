#!/usr/bin/env python3
"""Compile the launcher catalog from locally supplied icon artwork on macOS."""

import argparse
import json
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--artwork', type=Path, required=True, help='A local icon, e.g. the Steam app’s Resources/App.icns')
    parser.add_argument('--output', type=Path, required=True, help='A new directory outside the source checkout')
    parser.add_argument('--ui-source', required=True, type=Path, help='Hydrated StarDuo shared UI source')
    args = parser.parse_args()
    artwork, output = args.artwork.resolve(), args.output.resolve()
    if not artwork.is_file() or output.exists() or output.is_relative_to(ROOT):
        parser.error('Supply an existing local image and a new external output directory.')
    output.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=output.parent) as working:
        work = Path(working)
        catalog = work/'Stardew.xcassets'
        icons = catalog/'AppIcon.appiconset'
        icons.mkdir(parents=True)
        metadata = {'info': {'version': 1, 'author': 'xcode'}}
        (catalog/'Contents.json').write_text(json.dumps(metadata))
        icon = icons/'icon.png'
        # Keep original pixels and color metadata when the PNG already fits Apple's catalog.
        icon_header = b'\x89PNG\r\n\x1a\n' + struct.pack('>I4sII', 13, b'IHDR', 1024, 1024)
        with artwork.open('rb') as source:
            ready = source.read(len(icon_header)) == icon_header
        if ready:
            shutil.copyfile(artwork, icon)
        else:
            subprocess.run(['sips', '-s', 'format', 'png', '-z', '1024', '1024', str(artwork), '--out', str(icon)], check=True)
        (icons/'Contents.json').write_text(json.dumps({**metadata, 'images': [
            {'filename': icon.name, 'idiom': 'universal', 'platform': 'ios', 'size': '1024x1024'}
        ]}))
        result = work/'LauncherAssets'
        result.mkdir()
        subprocess.run(['xcrun', 'actool', str(catalog), '--platform', 'iphoneos', '--target-device', 'iphone',
                        '--target-device', 'ipad', '--minimum-deployment-target', '18.0', '--app-icon', 'AppIcon',
                        '--output-partial-info-plist', str(work/'Icons.plist'), '--compile', str(result)], check=True)
        if not (result/'Assets.car').is_file():
            raise RuntimeError('The icon catalog was not generated.')
        for pixels, name in [(120, 'AppIcon60x60@2x.png'), (152, 'AppIcon76x76@2x~ipad.png')]:
            if not (result/name).is_file():
                subprocess.run(['sips', '-z', str(pixels), str(pixels), str(icon), '--out', str(result/name)], check=True)
        (result/'dm').mkdir()
        shutil.copyfile(ROOT/'packaging/launcher.json', result/'dm/launcher.json')
        translations = result/'zh-Hans.lproj'
        translations.mkdir()
        for name in ('ResidentMod.strings', 'Resources.strings', 'SaveSync.strings'):
            shutil.copyfile(args.ui_source/'dm/ios/Sources/zh-Hans.lproj'/name, translations/name)
        result.rename(output)
    print(output)


if __name__ == '__main__':
    main()
