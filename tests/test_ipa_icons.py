"""Synthetic iPhone/iPad home icon checks. No Steam assets or account required."""
import json
from pathlib import Path
import plistlib
import tempfile
import unittest
import zipfile

from scripts.build_identity import ORIENTATIONS, STAMP
from scripts.game_icons import SIZES, encode
from tools.ipa_icons import APP, BUNDLE, sync_icons


class IpaIconTests(unittest.TestCase):
    stamp = dict(version='2.5.0', build='338', sourceId='a'*64)

    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.root = Path(scratch.name)
        self.client = self.package('mac-source', 2)
        self.mac = self.package('mac-offline', 1)
        self.win = self.package('windows-offline', 1)
        self.output = self.root / 'updated.ipa'

    def package(self, method, colour, *, bad_ipad=False, extra=None, missing=None):
        path = self.root / (method+'.ipa')
        standalone = method == 'mac-source'
        info = dict(DTPlatformName='iphoneos', UIDeviceFamily=[1, 2], CFBundleShortVersionString='2.5.0',
                    CFBundleIdentifier=BUNDLE if standalone else 'test.builder',
                    CFBundleVersion='338', UISupportedInterfaceOrientations=sorted(ORIENTATIONS))
        for suffix in ('', '~ipad'):
            names = ['AppIcon60x60']
            if suffix and not bad_ipad:
                names += ['AppIcon76x76', 'AppIcon83.5x83.5']
            info['CFBundleIcons'+suffix] = dict(CFBundlePrimaryIcon=dict(CFBundleIconFiles=names))
        identity = dict(**self.stamp, method=method, resources='on-device' if standalone else 'full')
        with zipfile.ZipFile(path, 'w') as z:
            z.writestr(APP+'Info.plist', plistlib.dumps(info))
            z.writestr(APP+STAMP, json.dumps(identity))
            z.writestr(APP+('PcCoreHost' if standalone else 'private'), b'payload')
            for size, name in SIZES.items():
                if size == missing:
                    continue
                z.writestr(APP+name, encode(bytes([colour])*size*size*3, size))
            if extra:
                z.writestr(APP+extra, b'extra')
        return path

    def test_only_four_images_change_and_output_is_new(self):
        original = self.client.read_bytes()
        with self.assertRaisesRegex(ValueError, 'Standalone icons differ'):
            sync_icons(self.client, self.mac, self.win, None, self.stamp)
        sync_icons(self.client, self.mac, self.win, self.output, self.stamp)
        sync_icons(self.output, self.mac, self.win, None, self.stamp)
        with zipfile.ZipFile(self.client) as old, zipfile.ZipFile(self.output) as new:
            self.assertEqual(old.namelist(), new.namelist())
            self.assertEqual({n for n in old.namelist() if old.read(n) != new.read(n)},
                             {APP+n for n in SIZES.values()})
        with self.assertRaises(FileExistsError):
            sync_icons(self.client, self.mac, self.win, self.client, self.stamp)
        self.assertEqual(self.client.read_bytes(), original)

    def test_different_builders_and_swapped_roles_rejected(self):
        self.package('windows-offline', 3)
        with self.assertRaisesRegex(ValueError, 'Mac and Windows'):
            sync_icons(self.client, self.mac, self.win, self.output, self.stamp)
        with self.assertRaises(ValueError):
            sync_icons(self.client, self.win, self.mac, self.output, self.stamp)
        self.assertFalse(self.output.exists())

    def test_missing_large_ipad_image_rejected(self):
        self.package('mac-offline', 1, missing=167)
        with self.assertRaisesRegex(ValueError, 'Missing or oversized icon'):
            sync_icons(self.client, self.mac, self.win, self.output, self.stamp)
        self.assertFalse(self.output.exists())

    def test_invalid_declaration_catalog_or_signature_rejected(self):
        for options in [dict(bad_ipad=True), dict(extra='Assets.car'), dict(extra='_CodeSignature/CodeResources')]:
            with self.subTest(options=options), self.assertRaises(ValueError):
                client = self.package('mac-source', 2, **options)
                sync_icons(client, self.mac, self.win, self.output, self.stamp)
            self.assertFalse(self.output.exists())
