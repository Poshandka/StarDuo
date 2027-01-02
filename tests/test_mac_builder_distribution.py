"""Test the public Mac archive with synthetic resources, no Steam or signing identity."""
import hashlib
import json
from pathlib import Path
import plistlib
import stat
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import build_mac_builder as builder
from scripts.mac_installer_view import finder_view


@unittest.skipIf(sys.platform == 'win32', 'Requires POSIX file modes')
class DistributionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.private = Path(tmp.name).resolve()
        self.app = self.private/'StarDuo Builder.app'
        self.exe = self.app/'Contents/MacOS/StarDuoBuilder'
        self.data = self.app/'Contents/Resources/Offline/common.tar.xz'
        self.exe.parent.mkdir(parents=True)
        self.data.parent.mkdir(parents=True)
        self.exe.write_bytes(b'placeholder')
        self.data.write_bytes(b'synthetic resource')
        self.zip = self.private/'Mac Builder.zip'

    @unittest.skipUnless(sys.platform == 'darwin', 'Mac release staging')
    def test_stage_exactly_two_installers(self):
        from contextlib import nullcontext
        from unittest.mock import patch
        from scripts import stage_builder_release as release

        version = (ROOT/'VERSION').read_text().strip()
        dmg = self.private/f'StarDuo-{version}-Mac-Universal.dmg'
        kit = self.private/f'StarDuo-{version}-Windows-x64.zip'
        dmg.write_bytes(b'image')
        for suffix in ('.verify.html', '.sha256', '.zip'):
            dmg.with_suffix(suffix).write_bytes(b'local only')
        with zipfile.ZipFile(kit, 'x') as z:
            z.writestr('VERSION', version)
            z.writestr('local/StarDuoBuild.json', json.dumps(dict(**release.release(), method='template')))
            z.writestr('ios-host.zip', b'template')
            z.writestr('StarDuo Builder.exe', b'exe')
            z.write(ROOT/release.author_links.WINDOWS, 'tools/StarDuoGui.cs')
            for name in release.author_links.ART:
                z.write(ROOT/'packaging/builder-art'/name, 'tools/art/' + name)
        art = self.app/'Contents/Resources/Art'
        art.mkdir(parents=True, exist_ok=True)
        for name in release.author_links.ART:
            (art/name).write_bytes((ROOT/'packaging/builder-art'/name).read_bytes())
        binary = self.app/'Contents/MacOS/StarDuoBuilder'
        binary.parent.mkdir(exist_ok=True)
        binary.write_bytes(b'\0'.join(site[2].encode() for site in release.author_links.SITES))
        dest = self.private/'release'
        with self.assertRaises(ValueError):
            release.stage(dmg.with_suffix('.zip'), kit, dest)
        self.assertFalse(dest.exists())
        (self.app/'Contents/Info.plist').write_bytes(plistlib.dumps(dict(
            CFBundleIdentifier='org.starduo.builder.mac', CFBundleVersion=(ROOT/'APP_BUILD').read_text().strip(),
            CFBundleShortVersionString=version, StarDuoSourceId=release.release()['sourceId'])))
        # Only the staging allowlist is under test. Real signature and image checks run at packaging.
        with patch.object(release, 'mounted', return_value=nullcontext(self.private)), \
                patch.object(release, 'verify_bundle'), patch.object(release, 'verify_template'), \
                patch.object(release.subprocess, 'run', return_value=subprocess.CompletedProcess([], 1)):
            pins = release.stage(dmg, kit, dest)
        self.assertEqual(pins['buildIdentity'], release.release())
        self.assertEqual({a['name'] for a in pins['assets']}, {dmg.name, kit.name})
        self.assertEqual({f.name for f in dest.iterdir()}, {dmg.name, kit.name})
        for src in (dmg, kit):
            self.assertEqual(src.read_bytes(), (dest/src.name).read_bytes())
        with self.assertRaises(FileExistsError):
            release.stage(dmg, kit, dest)

    def test_fix_only_distribution_permissions(self):
        signature = self.app/'Contents/_CodeSignature/CodeResources'
        signature.parent.mkdir()
        signature.touch()
        for path in [self.app, *self.app.rglob('*')]:
            path.chmod(0o700)
        builder.normalize_modes(self.app)
        self.assertEqual(stat.S_IMODE(self.private.stat().st_mode), 0o700)
        for path in [self.app, *self.app.rglob('*')]:
            expected = 0o644 if path in (self.data, signature) else 0o755
            self.assertEqual(stat.S_IMODE(path.stat().st_mode), expected, path)
        self.exe.chmod(0o700)
        with self.assertRaisesRegex(ValueError, 'permissions'):
            builder.verify_bundle(self.app)

    def test_refuse_link_to_private_file(self):
        private = self.private/'private'
        private.touch()
        private.chmod(0o600)
        (self.data.parent/'link').symlink_to(private)
        with self.assertRaisesRegex(ValueError, 'Unexpected entry'):
            builder.normalize_modes(self.app)
        self.assertEqual(stat.S_IMODE(private.stat().st_mode), 0o600)

    def test_preserve_existing_sidecars_and_bundle(self):
        with self.assertRaises(ValueError):
            builder.export_archive(self.app, self.app/'nested.zip')
        for suffix in ('.zip.sha256', '.verify.html'):
            existing = self.zip.with_suffix(suffix)
            existing.write_bytes(b'keep')
            with self.assertRaises(FileExistsError):
                builder.export_archive(self.app, self.zip)
            self.assertEqual(existing.read_bytes(), b'keep')
            self.assertFalse(self.zip.exists())
            existing.unlink()

    def test_dmg_and_zip_have_distinct_instructions_and_hashes(self):
        for suffix in ['.dmg', '.zip']:
            target = self.zip.with_suffix(suffix)
            with builder.release_file(self.app, target, suffix) as stage:
                stage.write_bytes(suffix.encode())
        for suffix, guide, instruction in [('.dmg', '.dmg.verify.html', '推出磁盘'),
                                            ('.zip', '.verify.html', '解压到新的可写文件夹')]:
            checksum = hashlib.sha256(suffix.encode()).hexdigest()
            page = self.zip.with_suffix(guide).read_text()
            self.assertNotIn('@@', page)
            self.assertIn(checksum, page)
            self.assertIn(f'accept="{suffix}"', page)
            self.assertIn(instruction, page)
            self.assertIn(checksum, self.zip.with_suffix(suffix + '.sha256').read_text())

    @unittest.skipUnless(sys.platform == 'darwin', 'Requires macOS file creation dates')
    def test_installer_view_contains_only_volume_paths(self):
        volume = self.private/'StarDuo 打包助手'
        (volume/'.background').mkdir(parents=True)
        picture = volume/'.background/Farm.tiff'
        picture.write_bytes(b'background')
        layout = finder_view(volume)
        self.assertEqual(layout, finder_view(volume))
        self.assertIn(b'/.background/Farm.tiff', layout)
        self.assertNotIn(str(self.private).encode(), layout)
        self.assertNotIn(str(self.private).encode('utf-16be'), layout)
        self.assertEqual(layout.count(b'Ilocblob'), 3)
        for label in ['StarDuo Builder.app', 'Applications', '首次打开指引.pdf']:
            self.assertIn(label.encode('utf-16be'), layout)
        picture.unlink()
        picture.symlink_to(self.data)
        with self.assertRaises(ValueError):
            finder_view(volume)

    @unittest.skipUnless(sys.platform == 'darwin', 'Requires Apple codesign and ditto')
    def test_signed_archive_roundtrip_and_tamper(self):
        if subprocess.run(['xcode-select', '-p'], capture_output=True).returncode:
            self.skipTest('Install the Mac command line developer tools to build the fixture')
        (self.app/'Contents/Info.plist').write_bytes(plistlib.dumps(dict(
            CFBundleIdentifier='org.starduo.tests.archive', CFBundlePackageType='APPL',
            CFBundleExecutable=self.exe.name, CFBundleVersion='1')))
        subprocess.run(['xcrun', 'clang', '-x', 'c', '-', '-o', self.exe],
                       input=b'int main(void) { return 0; }\n', check=True)
        builder.normalize_modes(self.app)
        subprocess.run(['codesign', '--force', '--sign', '-', '--timestamp=none', self.app], check=True)
        builder.normalize_modes(self.app)
        builder.export_archive(self.app, self.zip)
        with zipfile.ZipFile(self.zip) as z:
            self.assertIsNone(z.testzip())
            for member in z.infolist():
                self.assertTrue(member.filename.startswith(self.app.name + '/'))
                executable = member.filename.endswith('/MacOS/StarDuoBuilder')
                expected = 0o755 if member.is_dir() or executable else 0o644
                self.assertEqual(stat.S_IMODE(member.external_attr >> 16), expected, member.filename)
        digest = hashlib.sha256(self.zip.read_bytes()).hexdigest()
        self.assertEqual(self.zip.with_suffix('.zip.sha256').read_text(), f'{digest}  {self.zip.name}\n')
        page = self.zip.with_suffix('.verify.html').read_text()
        for item in (digest, str(self.zip.stat().st_size), self.zip.name):
            self.assertIn(item, page)
        self.assertNotIn('@@', page)
        self.data.write_bytes(b'changed')
        rejected = self.private/'rejected.zip'
        with self.assertRaises(subprocess.CalledProcessError):
            builder.export_archive(self.app, rejected)
        self.assertEqual(list(self.private.glob('rejected.*')), [])


if __name__ == '__main__':
    unittest.main()
