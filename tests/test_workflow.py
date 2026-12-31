"""Synthetic local gate tests. No signed builds, Git writes, or network access."""
import hashlib
import json
from pathlib import Path
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from tools import workflow as flow


class WorkflowTests(unittest.TestCase):
    def setUp(self):
        work = tempfile.TemporaryDirectory()
        self.addCleanup(work.cleanup)
        self.base = Path(work.name)
        self.identity = dict(version='2.3.6', build='292', sourceId='a'*64)
        self.commit = 'b'*40
        self.pins = dict(tag_name='v2.3.6', buildIdentity=self.identity, assets=[])
        self.pin = self.base/'2.3.6.json'
        self.pin.write_text(json.dumps(self.pins))

    def test_published_identity_is_immutable_and_numbers_are_numeric(self):
        self.assertEqual(flow.check_versions(self.identity, self.base), self.pins)
        def check(**options):
            return flow.check_versions({**self.identity, **options}, self.base)
        self.assertIsNone(check(version='2.3.10', build='1001'))
        for invalid in [dict(build='293'), dict(version='2.3.7'), dict(sourceId='0'*64),
                        dict(version='2.3.8', build='88'), dict(build='0292'),
                        dict(version='2.03.06'), dict(version='2.3.6-dev')]:
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                check(**invalid)
        self.pin.rename(self.base/'2.3.7.json')
        with self.assertRaises(ValueError):
            check()

    def test_existing_tag_cannot_be_repinned(self):
        old = 'RELEASES/2.3.5.json'
        with patch.object(flow, 'ROOT', self.base), patch.object(flow, 'git',
                side_effect=['v2.3.5', old, 'tagFile', 'changed']):
            (self.base/'RELEASES').mkdir()
            (self.base/old).touch()
            with self.assertRaisesRegex(ValueError, 'Published checksums changed'):
                flow.check_published_history()

    def test_assets_allow_only_the_two_pinned_files(self):
        assets = self.base/'assets'
        assets.mkdir()
        for name in flow.release_names(self.identity['version']):
            path = assets/name
            path.write_bytes(name.encode())
            self.pins['assets'].append(dict(name=name, digest='sha256:'+flow.digest(path)))
        self.assertEqual(len(flow.check_assets(self.pins, assets)), 2)
        extra = assets/'personal.ipa'
        extra.touch()
        with self.assertRaises(ValueError):
            flow.check_assets(self.pins, assets)
        extra.unlink()
        path.write_bytes(b'changed')
        with self.assertRaises(ValueError):
            flow.check_assets(self.pins, assets)
        path.unlink()
        path.symlink_to(self.pin)
        with self.assertRaises(ValueError):
            flow.check_assets(self.pins, assets)

    def test_standalone_supplement_keeps_both_builders_and_rejects_private_ipas(self):
        self.assertIsNone(flow.standalone_record(self.identity, self.base))
        assets = self.base/'files'
        assets.mkdir()
        for name in flow.release_names(self.identity['version']):
            (assets/name).write_bytes(name.encode())
            self.pins['assets'].append(dict(name=name, digest='sha256:'+flow.digest(assets/name)))
        ipa = assets/'StarDuo-2.3.6-Standalone.ipa'
        ipa.write_bytes(b'test')
        entry = dict(name=ipa.name, digest='sha256:'+flow.digest(ipa), size=4)
        folder = self.base/'standalone'
        folder.mkdir()
        pin = folder/self.pin.name
        data = dict(tag_name='v2.3.6', buildIdentity=self.identity, resources='on-device', asset=entry)
        pin.write_text(json.dumps(data))
        record = flow.standalone_record(self.identity, self.base)
        with patch.object(flow, 'validate_ipa', return_value=dict(resources='on-device')) as check:
            self.assertEqual(len(flow.check_assets(self.pins, assets, record)), 3)
            check.assert_called_once_with(ipa, self.identity, 'mac-source')
            check.return_value = dict(resources='full')
            with self.assertRaises(ValueError):
                flow.check_assets(self.pins, assets, record)
        ipa.write_bytes(b'edit')
        with self.assertRaises(ValueError):
            flow.check_assets(self.pins, assets, record)
        ipa.unlink()
        with self.assertRaises(ValueError):
            flow.check_assets(self.pins, assets, record)
        pin.write_text(json.dumps(dict(data, tag_name='v2.3.5')))
        with self.assertRaises(ValueError):
            flow.standalone_record(self.identity, self.base)

    def test_next_standalone_archive_requires_both_icon_references(self):
        stamp = dict(self.identity, version='2.5.1')
        pins = dict(buildIdentity=stamp, assets=[])
        assets = self.base/'new'
        assets.mkdir()
        for name in flow.release_names(stamp['version']):
            path = assets/name
            path.write_bytes(b'assistant')
            pins['assets'].append(dict(name=name, digest='sha256:'+flow.digest(path)))
        client = dict(name='standalone.ipa', digest='verified')
        (assets/client['name']).touch()
        with patch.object(flow, 'check_standalone'), patch('tools.ipa_icons.sync_icons') as sync:
            with self.assertRaisesRegex(ValueError, 'both private builder IPAs'):
                flow.check_assets(pins, assets, client)
            mac, win = self.base/'mac.ipa', self.base/'win.ipa'
            flow.check_assets(pins, assets, client, mac_ipa=mac, windows_ipa=win)
            sync.assert_called_once_with(assets/client['name'], mac, win, None, stamp)

    def test_report_has_to_match_the_run_and_logs(self):
        path = self.base/'summary.json'
        checks = []
        for n in flow.check_names('core'):
            log = self.base/(n+'.log')
            log.write_bytes(n.encode())
            checks.append(dict(name=n, status='passed', sha256=hashlib.sha256(n.encode()).hexdigest(),
                               log=log.name, tests=1, skipped=0, cases=1))
        data = dict(**self.identity, schema=1, suite='core', status='passed', commit=self.commit, checks=checks)
        def check(**overrides):
            path.write_text(json.dumps({**data, **overrides}))
            return flow.check_report(path, self.identity, self.commit)
        self.assertEqual(check(), data)
        with self.assertRaises(ValueError):
            flow.check_report(path, self.identity, self.commit, strict=True)
        check(localInputs=True)
        self.assertTrue(flow.check_report(path, self.identity, self.commit, strict=True)['localInputs'])
        for invalid in [dict(commit=None), dict(commit='c'*40), dict(build='291'), dict(status='failed'),
                        dict(suite='quick'), dict(checks=checks[:-1]),
                        dict(checks=[dict(checks[0], skipped=1), *checks[1:]]),
                        dict(checks=[dict(checks[0], log='../other'), *checks[1:]])]:
            with self.subTest(invalid=invalid), self.assertRaises(ValueError):
                check(**invalid)
        log.write_bytes(b'changed')
        with self.assertRaises(ValueError):
            check()

    def test_archival_refuses_clobber_and_cleans_up_failed_export(self):
        out = self.base/'private'
        with patch.object(flow, 'git', side_effect=OSError('no space')):
            with self.assertRaises(OSError):
                flow.archive(out, self.identity, self.commit, {}, None)
            self.assertFalse(out.exists())
            out.mkdir()
            (out/'keep').touch()
            with self.assertRaises(FileExistsError):
                flow.archive(out, self.identity, self.commit, {}, None)
            self.assertTrue((out/'keep').exists())
