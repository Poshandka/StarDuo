"""Public iOS template handoff tests with generated inputs only."""
import hashlib
import io
import json
from pathlib import Path
import plistlib
import stat
import sys
import tempfile
import unittest
from unittest import mock
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import mac_offline_kit as kit
from scripts.build_identity import ORIENTATIONS, STAMP, release

CURRENT = dict(**release(), method="template", commit=None)

PREFIX = 'Payload/PcCoreHost.app/'
MANIFEST = 'starduo-template.json'
WINDOWS_SHA = json.loads((ROOT/'packaging/windows-steam.json').read_bytes())['assemblies']['Stardew Valley.dll']


def host(payload=b'host', *, extra=None, metadata=None, info=None, symlink=None):
    entries = {
        STAMP: json.dumps(CURRENT).encode(),
        'Info.plist': plistlib.dumps(dict({
            'UISupportedInterfaceOrientations': sorted(ORIENTATIONS),
            'DTPlatformName': 'iphoneos', 'UIDeviceFamily': [1, 2],
            'CFBundleShortVersionString': (ROOT/'VERSION').read_text().strip(),
            'CFBundleVersion': (ROOT/'APP_BUILD').read_text().strip(),
        }, **(info or {}))),
        'PcCoreHost': payload,
        'System.Linq.aotdata.arm64': b'BCL',
        'ThirdPartyNotices/ContentPatcher.txt': b'notice',
        'ThirdPartyNotices/SpacechaseFrameworks.txt': b'notice',
        **(extra or {})
    }
    data = io.BytesIO()
    with zipfile.ZipFile(data, 'w') as archive:
        files = []
        for name, contents in entries.items():
            member = zipfile.ZipInfo(PREFIX + name)
            member.external_attr = ((stat.S_IFLNK if name == symlink else stat.S_IFREG) | 0o755) << 16
            archive.writestr(member, contents)
            files.append(dict(path=member.filename, bytes=len(contents), sha256=hashlib.sha256(contents).hexdigest(),
                              externalAttributes=member.external_attr - (1 << 32)))
        manifest = dict(buildIdentity=CURRENT, appPrefix=PREFIX, format='starduo-portable-host-v2', files=files,
                        supportedOriginalSHA256=[WINDOWS_SHA], gameContentIncluded=False, gameAotIncluded=False,
                        originalGameAssembliesIncluded=False, brandingIncluded=False, preparePlantableRule=True,
                        nativeModules=[dict(module='System.Linq.aotdata.arm64', dependencies=['System.Linq'])])
        manifest.update(metadata or {})
        archive.writestr(MANIFEST, json.dumps(manifest))
    return data.getvalue()


class OfflineHostTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.work = Path(tmp.name)
        self.source = self.work/'ios-host.zip'
        self.target = self.work/'mac.zip'

    def test_local_host_requires_pin_and_keeps_verified_bytes(self):
        original = host()
        self.source.write_bytes(original)
        digest = kit.sha256(self.source)
        link = self.work/'link'
        link.symlink_to(self.source)
        for path, pin in ((None, digest), (self.source, None), (self.source, 'bad'), (link, digest),
                          (self.source, 'f'*64), (self.work, digest)):
            with self.assertRaises(ValueError):
                kit.pinned_host(path, pin)
        with self.assertRaises(ValueError):
            kit.pinned_host(None, None)
        verified = kit.pinned_host(self.source, digest.upper())
        self.source.write_bytes(b'changed')
        self.assertEqual(verified, original)

    def test_only_supported_input_changes(self):
        self.source.write_bytes(host())
        kit.mac_template(self.source, self.target, [self.work])
        with zipfile.ZipFile(self.source) as src, zipfile.ZipFile(self.target) as dst:
            self.assertEqual(dst.namelist(), src.namelist())
            for file in src.namelist():
                self.assertEqual(dst.getinfo(file).external_attr, src.getinfo(file).external_attr)
                if file != MANIFEST:
                    self.assertEqual(dst.read(file), src.read(file))
            expected = json.loads(src.read(MANIFEST))
            expected['supportedOriginalSHA256'] = [kit.starduo.SUPPORTED_SHA256]
            self.assertEqual(json.loads(dst.read(MANIFEST)), expected)

    def test_matching_outer_hash_does_not_authorize_invalid_host(self):
        bad = [
            host(info={'CFBundleVersion': '0'}),
            host(info={'UISupportedInterfaceOrientations~ipad': ['UIInterfaceOrientationPortrait']}),
            host(metadata={'buildIdentity': dict(CURRENT, sourceId='b'*64)}),
            host(metadata={'buildIdentity': None}),
            host(info={'CFBundleShortVersionString': 'older'}),
            host(info={'DTPlatformName': 'iphonesimulator'}),
            host(metadata={'supportedOriginalSHA256': [WINDOWS_SHA, 'f'*64]}),
            host(metadata={'gameAotIncluded': True}),
            host(metadata={'gameContentIncluded': True}),
            host(metadata={'nativeModules': [{'module': 'System.Linq.aotdata.arm64', 'dependencies': ['Stardew Valley']}]}),
            host(symlink='PcCoreHost'),
        ]
        for name in ('Content/test.txt', '../file', 'GameRuntime/Stardew Valley.dll', 'Saves/Farm/SaveGameInfo',
                     'test.mobileprovision', 'FrameworkMods/Mod.zip', 'GameRuntime/SourceSymbols/game.pe'):
            bad.append(host(extra={name: b'private'}))
        for n, data in enumerate(bad):
            with self.subTest(case=n):
                self.source.write_bytes(data)
                kit.pinned_host(self.source, kit.sha256(self.source))
                with self.assertRaises(ValueError):
                    kit.mac_template(self.source, self.target, [self.work])
                self.assertFalse(self.target.exists())

    def test_legacy_readers_never_supply_the_host(self):
        release = self.work/'Windows.zip'
        with zipfile.ZipFile(release, 'w') as archive:
            archive.writestr('ios-host.zip', host(b'legacy'))
            archive.writestr('local/build_stardew_wiki.mjs', b'helper')
            archive.writestr('tools/unrelated.exe', b'not for Mac')
        runtime = self.work/'runtime'
        runtime.mkdir()
        with mock.patch.object(kit, 'verified_download', return_value=True), self.assertRaises(ValueError):
            kit.prepare_common(release, self.work, self.work/'game', self.work, self.work/'dotnet', self.work/'cache', {})
        wanted = b'new'
        work = self.work/wanted.decode()
        common = work/'common'
        common.mkdir(parents=True)
        override = host(wanted)
        with mock.patch.object(kit, 'verified_download', return_value=True) as verify, \
                mock.patch.object(kit, 'compile_host', return_value=runtime):
            digest = kit.prepare_common(release, common, work/'game', work, work/'dotnet', work/'cache', {}, override)
            verify.assert_called_once_with('portable-kit-2.2.9', release)
        with zipfile.ZipFile(common/'ios-host.zip') as result:
            self.assertEqual(result.read(PREFIX+'PcCoreHost'), wanted)
        self.assertEqual(digest, kit.sha256(common/'ios-host.zip'))
        self.assertEqual((common/'local/build_stardew_wiki.mjs').read_bytes(), b'helper')
        self.assertEqual((common/'local/game_icons.py').read_bytes(), (ROOT/'scripts/game_icons.py').read_bytes())
        self.assertEqual((common/'local/custom_content.mjs').read_bytes(), (ROOT/'scripts/custom_content.mjs').read_bytes())
        self.assertFalse((common/'tools').exists())


if __name__ == '__main__':
    unittest.main()
