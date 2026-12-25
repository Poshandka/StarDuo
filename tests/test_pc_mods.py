"""The same scanner is distributed in both desktop assistants."""
import hashlib
import json
from pathlib import Path
import tempfile
import unittest
from unittest.mock import patch
import zipfile

from scripts import pc_mods as pc


class PcMods(unittest.TestCase):
    def setUp(self):
        context = tempfile.TemporaryDirectory()
        self.addCleanup(context.cleanup)
        self.home = Path(context.name)
        self.root = self.home/'Steam 游戏目录/Mods'
        self.root.mkdir(parents=True)
        self.stage = self.home/'selected'

    def add(self, uid, version='1.0', provider=None, folder=None, **extra):
        base = self.root/(folder or uid)
        base.mkdir(parents=True)
        obj = dict(UniqueID=uid, Name=uid, Version=version, **extra)
        if provider:
            obj['ContentPackFor'] = dict(UniqueID=provider)
            (base/'content.json').write_text('{}')
        else:
            obj['EntryDll'] = 'plugin.dll'
            header = bytearray(240)
            header[:2] = b'MZ'
            header[60] = 64
            header[64:68] = b'PE\0\0'
            header[84] = 216
            header[88:90] = b'\x0b\x01'
            header.extend(bytes(80))
            header[296:304] = b'\1\0\0\0H\0\0\0'
            (base/'plugin.dll').write_bytes(header)
        text = json.dumps(obj)[:-1] + ', /* comment */ }'
        (base/'manifest.json').write_text(text, encoding='utf-8-sig')
        return base

    def rows(self, target='ipa', frameworks='none'):
        return {r['id']: r for r in pc.scan(self.root, target, frameworks)}

    def test_nested_group_with_config_and_disabled_file(self):
        parent = self.add('Test.Base', folder='Group/Base')
        folder = self.add('Test.Pack', provider='test.base', folder='Group/中文 包',
                          Description='https://example.invalid//a,}', Dependencies=[dict(UniqueID='Optional', IsRequired=False)])
        self.add('Hidden', folder='.skip')
        self.add('Unchecked')
        config = b'\xef\xbb\xbf{ "x": 42 }\r\n'
        (folder/'config.json').write_bytes(config)
        (folder/'Saves').mkdir()
        (folder/'Saves/save').write_text('must not transfer')
        rows = self.rows()
        self.assertEqual(len(rows), 3)
        row = rows['Test.Pack']
        self.assertEqual(row['needs'], [rows['Test.Base']['key']])
        self.assertTrue(row['config'])
        with self.assertRaisesRegex(ValueError, '前置'):
            pc.stage(self.root, 'ipa', 'none', [row['key']], self.stage)
        pc.stage(self.root, 'ipa', 'none', [row['key'], *row['needs']], self.stage)
        self.assertEqual({p.name for p in self.stage.iterdir()}, {'Test.Base.zip','Test.Pack.zip'})
        with zipfile.ZipFile(self.stage/'Test.Pack.zip') as z:
            self.assertEqual(z.read('Test.Pack/config.json'), config)
            self.assertFalse(any('Saves' in n for n in z.namelist()))
        self.assertTrue((parent/'plugin.dll').exists())

    def test_no_per_save_ftm_data_in_bundles(self):
        ftm = self.add('Esca.FarmTypeManager', '1.26.1')
        pack = self.add('Test.FTM', provider='Esca.FarmTypeManager')
        for folder in (ftm, pack):
            (folder/'config.json').write_bytes(b'{"enabled":true}')
            (folder/'data').mkdir()
            (folder/'data/default.json').write_text('{}')
            (folder/'data/Farm_Name_1234_SaveData.save').write_bytes(b'progress')
        (ftm/'data/Farm_Name_1234.json').write_bytes(b'per save')
        (pack/'data/texture_1234.json').write_bytes(b'pack asset')
        pc.stage(self.root,'ipa','none',[r['key'] for r in self.rows().values()],self.stage)
        for folder in (ftm, pack):
            uid = folder.name
            with zipfile.ZipFile(self.stage/(uid+'.zip')) as z:
                self.assertFalse(any('Farm_Name' in n for n in z.namelist()))
                self.assertIn(uid+'/data/default.json', z.namelist())
                self.assertIn(uid+'/config.json', z.namelist())
                if folder == pack:
                    self.assertIn(uid+'/data/texture_1234.json', z.namelist())

    def test_conflicting_missing_and_unavailable(self):
        self.add('Dupe')
        self.add('DUPE', folder='conflict')
        self.add('Needs', provider='Dupe')
        self.add('Future', MinimumApiVersion='4.5.3')
        self.add('NoLoader', provider='Missing.Required')
        self.add('Broken').joinpath('plugin.dll').unlink()
        self.add('Unmanaged').joinpath('plugin.dll').write_text('wrong')
        rows = self.rows()
        self.assertTrue(all(r['blocked'] for r in rows.values()))
        self.assertIn('Missing.Required', rows['NoLoader']['note'])
        self.assertIn('SMAPI', rows['Future']['note'])

    def test_versions_and_builtin(self):
        self.add('Pack', provider='Pathoschild.ContentPatcher')
        self.add('Base', '2.1-rc.1')
        self.add('Required', Dependencies=[dict(UniqueID='Base', MinimumVersion='2.1')])
        self.assertTrue(self.rows()['Pack']['blocked'])
        self.assertTrue(self.rows()['Required']['blocked'])
        self.assertFalse(self.rows(frameworks='cp')['Pack']['blocked'])
        self.add('Pathoschild.ContentPatcher')
        self.assertTrue(self.rows(frameworks='cp')['Pathoschild.ContentPatcher']['blocked'])
        self.assertFalse(self.rows()['Pathoschild.ContentPatcher']['blocked'])

    def test_stale_and_linked_input(self):
        p = self.add('Pack')
        key = self.rows()['Pack']['key']
        (p/'manifest.json').write_text('{}')
        with self.assertRaisesRegex(ValueError, '已变化'):
            pc.stage(self.root,'ipa','none',[key],self.stage)
        other = self.add('Other')
        (other/'escape').symlink_to(p, target_is_directory=True)
        self.assertTrue(self.rows()['Other']['blocked'])

    def test_cycle_and_broken_json(self):
        self.add('A', provider='B')
        self.add('B', provider='A')
        self.add('Bad').joinpath('manifest.json').write_text('wrong')
        self.assertTrue(all(r['blocked'] for r in pc.scan(self.root,'ipa','none')))

    def test_sve_and_rsv(self):
        for group, ver in ((pc.SVE, '1.15.10'), (pc.RSV, '2.5.17')):
            self.add(group[0], ver, 'Pathoschild.ContentPatcher')
            self.add(group[1], ver)
            self.add(group[-1], ver, 'Esca.FarmTypeManager')
        self.add(pc.RSV[2], '2.5.17', 'PeacefulEnd.CustomCompanions')
        rows = self.rows(frameworks='cp')
        self.assertTrue(all(rows[k]['blocked'] for k in (*pc.SVE, *pc.RSV)))
        self.assertIn('Esca.FarmTypeManager', rows[pc.SVE[-1]]['note'])
        self.assertIn('PeacefulEnd.CustomCompanions', rows[pc.RSV[2]]['note'])
        self.add('Esca.FarmTypeManager')
        self.add('PeacefulEnd.CustomCompanions')
        rows = self.rows(frameworks='cp')
        self.assertEqual(len(rows[pc.SVE[1]]['needs']), 3)
        self.assertEqual(len(rows[pc.RSV[1]]['needs']), 5)

    def test_rsv_only_literal_music(self):
        folder = self.add(pc.RSV[0])
        (folder/'Data').mkdir()
        (folder/'Data/Music.json').write_text(json.dumps({'Changes': [
            dict(Action='EditData',Target='Data/AudioChanges',Entries=dict(A=dict(
                FilePaths=['{{AbsoluteFilePath: Assets/Music/test.ogg}}']))),
            dict(Action='EditData',Target='Data/AudioChanges',When={},Entries=dict(X=dict(
                FilePaths=['{{AbsoluteFilePath: Assets/Music/unused.ogg}}'])))
        ]}))
        self.assertEqual(pc.missing_rsv_audio({n:p for p,n in pc.payload(folder)}),1)
        (folder/'Assets/Music').mkdir(parents=True)
        (folder/'Assets/Music/test.ogg').touch()
        self.assertEqual(pc.missing_rsv_audio({n:p for p,n in pc.payload(folder)}),0)

    def test_platform_and_host(self):
        self.add('PeacefulEnd.AlternativeTextures', '8.0.0')
        with patch.object(pc, 'legacy_kit', return_value=True):
            self.assertTrue(self.rows()['PeacefulEnd.AlternativeTextures']['blocked'])
            self.assertFalse(self.rows('windows')['PeacefulEnd.AlternativeTextures']['blocked'])

    def test_attach_without_changing_existing_members(self):
        self.add('Example')
        pc.stage(self.root,'ipa','none',[self.rows()['Example']['key']], self.stage)
        for mode, base, marker in [('windows','Stardew','Stardew.exe'), ('ipa','Payload/Game.app','Info.plist')]:
            out = self.home/(mode+'.zip')
            with zipfile.ZipFile(out,'x') as z:
                z.writestr(base+'/'+marker,b'original')
            pc.attach(out,mode,self.stage)
            with zipfile.ZipFile(out) as z:
                self.assertEqual(z.read(base+'/'+marker), b'original')
                self.assertEqual(z.read(base+'/FrameworkMods/Example.zip'),(self.stage/'Example.zip').read_bytes())
            original = hashlib.sha256(out.read_bytes()).hexdigest()
            with self.assertRaisesRegex(ValueError, '重复'):
                pc.attach(out,mode,self.stage)
            self.assertEqual(original,hashlib.sha256(out.read_bytes()).hexdigest())
