"""Check the on-device packaging boundary without Apple tools or private game files."""
import hashlib
import json
from pathlib import Path
import plistlib
import sys
import tempfile
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from Mobile import build
from scripts.build_identity import source_id


class StandaloneTests(unittest.TestCase):
    def setUp(self):
        temporary = tempfile.TemporaryDirectory()
        self.addCleanup(temporary.cleanup)
        self.app = Path(temporary.name) / 'Test.app'
        self.app.mkdir()
        self.info = dict(CFBundleIdentifier=build.BUNDLE, UIDeviceFamily=[1, 2],
                         DTPlatformName='iphoneos', UIFileSharingEnabled=True,
                         BGTaskSchedulerPermittedIdentifiers=[build.BUNDLE + '.transfer.game'],
                         UIBackgroundModes=['processing'])
        (self.app/'Info.plist').write_bytes(plistlib.dumps(self.info))
        for name in ('Local.dll', 'PcCoreHost.dll', 'ios-framework.bin', 'StarDuo.png',
                     'StarDuo.ModRuntime.dll', 'MonoGame.Framework.dll', 'dm/launcher.json'):
            target = self.app/name
            target.parent.mkdir(exist_ok=True)
            target.touch()
        (self.app/'Author').mkdir()
        for icon in ('github.png', 'redbook.png'):
            (self.app/'Author'/icon).write_bytes((ROOT/'packaging/builder-art'/icon).read_bytes())
        for name in ('StarDuo.ModLibrary', 'ModManagement', 'Local', 'StarDuo.ModRuntime',
                     'MonoGame.Framework', 'System.Collections', 'System.Linq'):
            (self.app/(name + '.aotdata.arm64')).touch()
        self.loader = self.app/'GameRuntime/StardewModdingAPI.dll'
        self.loader.parent.mkdir()
        data = b'ReadSlice PlainOperand'
        self.loader.write_bytes(data)
        self.tmx = self.loader.parent/'smapi-internal/TMXTile.dll'
        self.tmx.parent.mkdir()
        self.tmx.write_bytes(b'ResolveStaticGid\x00SetRotationValue\x00SetFlip\x00')
        self.index_runtime()
        build.validate(self.app)

    def test_author_icons_must_match_the_builder(self):
        for icon in ('github.png', 'redbook.png'):
            path = self.app/'Author'/icon
            data = path.read_bytes()
            for wrong in (b'different', None):
                if wrong is None:
                    path.unlink()
                else:
                    path.write_bytes(wrong)
                with self.assertRaisesRegex(ValueError, 'author icon'):
                    build.validate(self.app)
            path.write_bytes(data)

    def index_runtime(self):
        entries = [dict(path=p.relative_to(self.loader.parent).as_posix(), bytes=p.stat().st_size,
                        sha256=hashlib.sha256(p.read_bytes()).hexdigest())
                   for p in (self.loader, self.tmx) if p.is_file()]
        (self.app/'GameRuntimeManifest.json').write_text(json.dumps(dict(files=entries)))

    def test_reject_unpaired_tmx_even_with_valid_manifest(self):
        for content in (b'ResolveStaticGid\x00__StarDuo_PrepareTmxIdentity\x00', None):
            with self.subTest(content=content):
                if content is None:
                    self.tmx.unlink()
                else:
                    self.tmx.write_bytes(content)
                self.index_runtime()
                with self.assertRaisesRegex(ValueError, 'portable TMXTile'):
                    build.validate(self.app)

    def test_report_linked_collector_not_runtime_help_strings(self):
        host = self.app/'PcCoreHost'
        serial = b'\x00nursery-size=512k,major=marksweep\x00'
        concurrent = b'\x00nursery-size=512k,major=marksweep-conc\x00'
        for data, expected in [(serial, 'marksweep'), (concurrent, 'marksweep-conc'),
                               (serial + concurrent, None), (b'marksweep-conc\x00', None),
                               (serial[:-1]+b'-future\x00', None), (b'', None)]:
            with self.subTest(expected=expected):
                host.write_bytes(data)
                self.assertEqual(build.embedded_sgen_major(host), expected)

    def test_report_both_sdk_and_override_without_inferring_order(self):
        host = self.app/'PcCoreHost'
        sdk = b'\x00nursery-size=512k,major=marksweep-conc\x00'
        device = b'\x00nursery-size=4m,major=marksweep-conc\x00'
        for data in (sdk + device, device + sdk + device):
            host.write_bytes(data)
            self.assertEqual(build.embedded_sgen_profiles(host),
                             [dict(nursery=k, major='marksweep-conc') for k in ('4m', '512k')])
            self.assertEqual(build.embedded_sgen_major(host), 'marksweep-conc')

    def test_preserve_321_container_and_background_identifier(self):
        self.assertEqual(build.BUNDLE, 'org.nxnative.labs.steam413150')
        for key, value in [('CFBundleIdentifier', 'test.other'), ('UIDeviceFamily', [2]),
                           ('BGTaskSchedulerPermittedIdentifiers', []), ('UIFileSharingEnabled', False)]:
            with self.subTest(key=key):
                (self.app/'Info.plist').write_bytes(plistlib.dumps({**self.info, key: value}))
                with self.assertRaisesRegex(ValueError, 'identity'):
                    build.validate(self.app)

    def test_reject_private_inputs_and_foreign_files(self):
        for name in ('Stardew Valley.dll', 'game.xnb', 'music.xwb', 'SaveGameInfo', 'CompiledCore.json',
                     'StarDuoFullPackage.json', 'GameRuntime/unknown.dll'):
            with self.subTest(file=name):
                path = self.app/name
                path.touch()
                with self.assertRaises(ValueError):
                    build.validate(self.app)
                path.unlink()

    def test_detect_modified_runtime_even_with_matching_length(self):
        self.loader.write_bytes(b'ReadSlice:PlainOperand')
        with self.assertRaisesRegex(ValueError, 'Unexpected SMAPI file'):
            build.validate(self.app)

    def test_reject_missing_aot_or_static_game_dependency(self):
        module = self.app/'Local.aotdata.arm64'
        module.unlink()
        with self.assertRaisesRegex(ValueError, 'Incomplete BCL'):
            build.validate(self.app)
        module.write_bytes(b'Stardew Valley\0' + b'A'*36 + b'\0')
        with self.assertRaisesRegex(ValueError, 'private game assemblies'):
            build.validate(self.app)

    def test_unified_fingerprint_includes_mobile_and_core(self):
        root = self.app.parent
        for name in ('VERSION', 'APP_BUILD', 'Directory.Build.props', 'starduo.cmd'):
            (root/name).touch()
        for name in ('Mobile/Home/Home.cs', 'Mobile/native.sh', 'Mobile/Font.ttf',
                     'Mobile/Steam/Network.swift', 'PcCoreHost/Program.cs'):
            with self.subTest(file=name):
                path = root/name
                path.parent.mkdir(parents=True, exist_ok=True)
                path.write_bytes(b'original')
                before = source_id(root)
                path.write_bytes(b'changed')
                self.assertNotEqual(before, source_id(root))
