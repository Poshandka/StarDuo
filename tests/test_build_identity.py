"""Synthetic cross-platform build checks. No Steam input, remote access or credentials."""
import hashlib
import json
from pathlib import Path
import plistlib
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import build_identity as bi, check_latest as latest


class IdentityTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.dir = Path(tmp.name)
        self.expected = bi.release()
        self.info = dict(CFBundleShortVersionString=self.expected['version'], CFBundleVersion=self.expected['build'],
                         DTPlatformName='iphoneos', UIDeviceFamily=[1, 2],
                         UISupportedInterfaceOrientations=sorted(bi.ORIENTATIONS))

    def test_both_offline_sources_and_native(self):
        ipa = self.dir/'test.ipa'
        for method in ['mac-source', 'mac-offline', 'windows-offline']:
            for fmt in [plistlib.FMT_XML, plistlib.FMT_BINARY]:
                with zipfile.ZipFile(ipa, 'w') as archive:
                    prefix = 'Payload/Test.app/'
                    archive.writestr(prefix+'Info.plist', plistlib.dumps(self.info, fmt=fmt))
                    stamp = dict(**self.expected, method=method, commit='a'*40)
                    archive.writestr(prefix+bi.STAMP, json.dumps(stamp))
                self.assertEqual(bi.validate_ipa(ipa, self.expected, method), stamp)
                with self.assertRaises(ValueError):
                    bi.validate_ipa(ipa, self.expected, 'template')
                with self.assertRaises(ValueError):
                    bi.validate_ipa(ipa, dict(self.expected, sourceId='1'*64), method)

    def test_missing_inverted_orientation_including_ipad_overrides(self):
        base = 'UISupportedInterfaceOrientations'
        for suffix in ['', '~ipad', '-iphoneos', '-iphoneos~ipad']:
            for missing in bi.ORIENTATIONS:
                bad = sorted(bi.ORIENTATIONS-{missing})
                for values in [bad, bad + [bad[0]]]:
                    with self.assertRaises(ValueError):
                        bi.validate_info({**self.info, base+suffix: values}, self.expected)
        for key, wrong in [('UIDeviceFamily',[1]), ('CFBundleVersion','0'), ('DTPlatformName','iphonesimulator')]:
            with self.assertRaises(ValueError):
                bi.validate_info({**self.info, key:wrong}, self.expected)

    def test_source_fingerprint_is_portable_and_ignores_products(self):
        root = self.dir
        for file in ['VERSION', 'APP_BUILD', 'Directory.Build.props', 'starduo.cmd']:
            (root/file).write_text('first\n')
        digest = bi.source_id(root)
        (root/'starduo.cmd').write_bytes(b'first\r\n')
        junk = root/'PcCoreHost/obj/cache.cs'
        junk.parent.mkdir(parents=True)
        junk.write_text('cache')
        self.assertEqual(bi.source_id(root), digest)
        (root/'PcCoreHost/Example.cs').write_text('change')
        self.assertNotEqual(bi.source_id(root), digest)
        self.assertIsNone(bi.clean_commit(root))

    def test_latest_lookup_stops_on_stale_dirty_or_offline(self):
        with patch.object(latest, 'clean_commit', return_value='c'*40) as local, \
                patch.object(subprocess, 'check_output', return_value='c'*40+'\trefs/heads/main\n') as remote:
            self.assertEqual(latest.require_latest(), 'c'*40)
            remote.return_value = 'd'*40+'\trefs/heads/main\n'
            with self.assertRaises(ValueError):
                latest.require_latest()
            remote.side_effect = subprocess.TimeoutExpired('git', 1)
            with self.assertRaises(subprocess.TimeoutExpired):
                latest.require_latest()
            local.return_value = None
            with self.assertRaises(ValueError):
                latest.require_latest()

    def test_release_checks_do_not_need_a_rest_token(self):
        tag = 'v'+self.expected['version']
        folder = self.dir/'RELEASES'
        folder.mkdir()
        file = folder/(self.expected['version']+'.json')
        publication = dict(buildIdentity=self.expected, tag_name=tag, assets=[])
        file.write_text(json.dumps(publication))
        with patch.object(latest.urllib.request, 'urlopen') as request:
            response = request.return_value.__enter__.return_value
            response.url = f'https://github.com/{latest.REPO}/releases/tag/{tag}'
            self.assertEqual(latest.latest_release(self.expected, self.dir), publication)
            self.assertEqual(request.call_args.args[0].method, 'HEAD')
            mac = self.dir/'Mac.dmg'
            mac.write_bytes(b'offline')
            publication['assets'] = [dict(name=f'StarDuo-{tag[1:]}-Mac-Universal.dmg',
                                          digest='sha256:'+hashlib.sha256(mac.read_bytes()).hexdigest())]
            latest.verify_installer(mac, self.expected, publication)
            mac.write_bytes(b'wrong')
            with self.assertRaises(ValueError):
                latest.verify_installer(mac, self.expected, publication)
            with self.assertRaises(ValueError):
                latest.latest_release(dict(self.expected, build='0'), self.dir)
            response.url += '-rc1'
            with self.assertRaises(ValueError):
                latest.latest_release(self.expected, self.dir)

    def test_installer_digest_and_same_version_wrong_source(self):
        version = self.expected['version']
        archive = self.dir/f'StarDuo-{version}-Windows-x64.zip'
        candidate = dict(name=archive.name)
        meta = dict(assets=[candidate], tag_name='v'+version)
        for wrong in [False, True]:
            with zipfile.ZipFile(archive, 'w') as z:
                z.writestr('VERSION', version)
                stamp = dict(self.expected, method='template')
                if wrong:
                    stamp['sourceId'] = 'a'*64
                z.writestr('local/'+bi.STAMP, json.dumps(stamp))
            candidate['digest'] = 'sha256:'+hashlib.sha256(archive.read_bytes()).hexdigest()
            if wrong:
                with self.assertRaises(ValueError):
                    latest.verify_installer(archive, self.expected, meta)
                continue
            latest.verify_installer(archive, self.expected, meta)
            for extra in [dict(tag_name='v1.0'), dict(prerelease=True), dict(assets=[dict(candidate, digest='-')])]:
                with self.assertRaises(ValueError):
                    latest.verify_installer(archive, self.expected, dict(meta, **extra))


if __name__ == '__main__':
    unittest.main()
