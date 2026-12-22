#!/usr/bin/env python3
"""Compile the launcher catalog from locally supplied icon artwork on macOS."""

import argparse
import json
from pathlib import Path
import shutil
import subprocess
import tempfile

import game_icons

ROOT = Path(__file__).resolve().parents[1]


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--artwork', type=Path, help='Optional custom Mac app icon')
    parser.add_argument('--node', type=Path)
    parser.add_argument('--xnb', type=Path)
    parser.add_argument('--content', type=Path)
    parser.add_argument('--output', type=Path, required=True, help='A new directory outside the source checkout')
    parser.add_argument('--ui-source', required=True, type=Path, help='Hydrated StarDuo shared UI source')
    args = parser.parse_args()
    artwork, output = args.artwork, args.output.resolve()
    if artwork is None and not (args.node and args.xnb and args.content):
        parser.error('Specify --artwork or --node, --xnb and the original Steam --content.')
    if (artwork is not None and not artwork.is_file()) or output.exists() or output.is_relative_to(ROOT):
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
        if artwork is None:
            rgb = game_icons.title_icon(args.node, args.xnb, args.content)
        else:
            try:
                rgb = game_icons.read_png(artwork)
            except ValueError:
                # Retain support for --icon with other Mac image formats or sizes.
                normalized = work/'converted.png'
                subprocess.run(['/usr/bin/sips', '-s', 'format', 'png', '-z', '1024', '1024',
                                str(artwork), '--out', str(normalized)], check=True)
                rgb = game_icons.read_png(normalized)
        icon.write_bytes(game_icons.encode(rgb, 1024))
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
        # Apple can emit device-dependent fallback PNGs. Use the same four sizes as the offline hosts.
        game_icons.write_icons(rgb, result)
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
