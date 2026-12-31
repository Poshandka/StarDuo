"""The same scanner is distributed in both desktop assistants."""
import hashlib
import json
from pathlib import Path
import shutil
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

    def nested(self, parent, path='examples/Guide', uid='Test.Example', title='Example content pack'):
        child = parent/path
        child.mkdir(parents=True, exist_ok=True)
        (child/'manifest.json').write_text(json.dumps(dict(Name=title, UniqueID=uid, Version='1.0.0',
            ContentPackFor=dict(UniqueID='Pathoschild.ContentPatcher'))))
        (child/'content.json').write_bytes(b'{}')
        return child

    def test_verified_embedded_examples_and_modified_copy(self):
        uid = 'NCarigon.BushBloomMod'
        base = self.add(uid, '1.3.1')
        (base/'config.json').write_bytes(b'{"mine":true}')
        child = self.nested(base)
        self.assertTrue(self.rows()[uid]['blocked'])  # never use a heuristic for 15792
        prefix = 'examples/Guide/'
        files = {prefix+p.name: p for p in child.iterdir()}
        pin = pc.example_digest(files, prefix)
        with patch.dict(pc.EXAMPLE_PACKS, {(uid.lower(), '1.3.1'): {prefix[:-1]: pin}}):
            row = self.rows()[uid]
            self.assertFalse(row['blocked'])
            self.assertEqual(row['examples'], [prefix[:-1]])
            self.assertEqual(pc.assistance([row]), [])
            self.assertNotIn('示例', row['note'])
            pc.stage(self.root, 'ipa', 'none', [row['key']], self.stage)
            with zipfile.ZipFile(self.stage/(uid+'.zip')) as z:
                self.assertEqual(z.read(uid+'/config.json'), b'{"mine":true}')
                self.assertEqual(len(z.namelist()), 3)
            (child/'content.json').write_bytes(b'[]')
            self.assertTrue(self.rows()[uid]['blocked'])
            with self.assertRaisesRegex(ValueError, '不可用'):
                pc.stage(self.root, 'ipa', 'none', [row['key']], self.home/'retry')
            (child/'content.json').write_bytes(b'{}')
            (child/'extra.png').write_bytes(b'custom')
            self.assertTrue(self.rows()[uid]['blocked'])

    def test_examples_folder_zip_independent_and_unrelated_files(self):
        base = self.add('Test.Parent')
        self.nested(base, 'ExAmPlEs/Guide')
        self.nested(base, 'example', 'Test.ExampleTwo')
        (base/'ExAmPlEs/keep.txt').write_bytes(b'notes')
        self.add('Example.Standalone', provider='Test.Parent', folder='examples/Standalone')
        for mode in ('ipa', 'windows', 'mac'):
            with self.subTest(mode=mode):
                rows = self.rows(mode)
                self.assertEqual(set(rows), {'Test.Parent', 'Example.Standalone'})
                pending = rows['Test.Parent']
                self.assertTrue(pending['blocked'])
                self.assertTrue(rows['Example.Standalone']['blocked'])
                self.assertTrue(rows['Example.Standalone']['waiting'])
                self.assertTrue(rows['Example.Standalone']['retry'])
                self.assertNotIn('missing', rows['Example.Standalone'])
                self.assertEqual(len(pending['suspected']), 2)
                issue, = pc.assistance(rows.values())
                self.assertEqual(issue['kind'], 'review')
                self.assertIn('ExAmPlEs/Guide', issue['detail'])
                self.assertEqual(pending['review'], issue['review'])
                with self.assertRaisesRegex(ValueError, '不可用'):
                    pc.stage(self.root, mode, 'none', [pending['key']], self.home/'unapproved')
                rows = {r['id']: r for r in pc.scan(self.root, mode, 'none', [issue['review']])}
                self.assertEqual(len(rows['Test.Parent']['confirmed']), 2)
                self.assertEqual(pc.assistance(rows.values()), [])
                self.assertNotIn('示例', rows['Test.Parent']['note'])
                self.assertFalse(any(row['blocked'] for row in rows.values()))
                dest = self.home/mode
                pc.stage(self.root, mode, 'none', [row['key'] for row in rows.values()], dest)
                with zipfile.ZipFile(dest/'Test.Parent.zip') as z:
                    self.assertEqual(z.read('Test.Parent/ExAmPlEs/keep.txt'), b'notes')
                    self.assertEqual(len(z.namelist()), 3)
                if mode == 'ipa':
                    with zipfile.ZipFile(self.root/'pack.zip', 'w') as z:
                        for path in base.rglob('*'):
                            if path.is_file():
                                z.write(path, 'Nested/Parent/'+path.relative_to(base).as_posix())
                    base.rename(self.home/'original')

    def test_mixed_examples_only_report_the_unresolved_directory(self):
        base = self.add('Host.Mix')
        known = self.nested(base, 'Examples/Auto', 'Test.Guide')
        moved = self.nested(base, 'Examples/Moved', 'Test.Moved')
        pins = {('host.mix', '1.0'): {
            'Examples/Auto': pc.example_digest({p.name: p for p in known.iterdir()}, ''),
            'Examples/Original': pc.example_digest({p.name: p for p in moved.iterdir()}, ''),
        }}
        with patch.dict(pc.EXAMPLE_PACKS, pins):
            row = self.rows()['Host.Mix']
            issue, = pc.assistance([row])
            self.assertEqual(issue['kind'], 'review')
            self.assertIn('Examples/Moved', issue['detail'])
            self.assertNotIn('Examples/Auto', issue['detail'])
            self.assertNotIn('已核对', issue['detail'])
            ready, = pc.scan(self.root, 'ipa', 'none', [issue['review']])
            self.assertEqual(set(ready['examples']), {'Examples/Auto', 'Examples/Moved'})
            self.assertEqual(pc.assistance([ready]), [])
            self.add('Needs.Map', Dependencies=[dict(UniqueID='Test.Missing')])
            rows = pc.scan(self.root, 'ipa', 'none', [issue['review']])
            self.assertEqual([item['kind'] for item in pc.assistance(rows)], ['missing'])

    def test_review_bound_to_one_parent_and_unchanged_example_bytes(self):
        a, b = self.add('Host.One'), self.add('Host.Two')
        first = self.nested(a, uid='One.Example')
        self.nested(b, uid='Two.Example')
        approval = self.rows()['Host.One']['review']
        rows = {r['id']: r for r in pc.scan(self.root, 'ipa', 'none', [approval])}
        self.assertFalse(rows['Host.One']['blocked'])
        self.assertTrue(rows['Host.Two']['blocked'])
        self.assertEqual(rows['Host.One']['key'], approval)
        pc.stage(self.root, 'ipa', 'none', [approval], self.stage)
        out = self.home/'app.ipa'
        with zipfile.ZipFile(out, 'w') as z:
            z.writestr('Payload/Game.app/Info.plist', b'test')
        with self.assertRaisesRegex(ValueError, '不符'):
            pc.attach(out, 'ipa', self.stage, [rows['Host.Two']['review']])
        pc.attach(out, 'ipa', self.stage, [approval])
        self.assertTrue(self.rows()['Host.One']['blocked'])  # a new session has no consent
        (first/'content.json').write_bytes(b'{"user":true}')
        changed = self.rows()['Host.One']
        self.assertNotEqual(approval, changed['review'])
        with self.assertRaisesRegex(ValueError, '不可用'):
            pc.stage(self.root, 'ipa', 'none', [approval], self.home/'stale')
        with self.assertRaisesRegex(ValueError, '已变化'):
            pc.package_files(rows['Host.One'], a, staging=True)
        (first/'config.json').write_bytes(b'{}')
        self.assertNotIn('review', self.rows()['Host.One'])

    def test_original_optional_example_is_automatic_only_under_verified_parent(self):
        base = self.add('Host.Maps')
        child = self.nested(base, 'Examples/Maps', 'Maps.Real', 'Extra town')
        prefix = 'Examples/Maps/'
        ref = pc.example_digest({prefix+p.name: p for p in child.iterdir()}, prefix)
        main = base/'manifest.json'
        original = pc.read_manifest(main)[1]
        pins = {('host.maps', '1.0'): (original, {prefix[:-1]: ref})}
        with patch.dict(pc.OPTIONAL_EXAMPLES, pins):
            auto = self.rows()['Host.Maps']
            self.assertFalse(auto['blocked'])
            self.assertNotIn('review', auto)
            self.assertEqual(auto['examples'], ['Examples/Maps'])
            pc.stage(self.root, 'windows', 'none', [auto['key']], self.stage)
            with zipfile.ZipFile(self.stage/'Host.Maps.zip') as z:
                self.assertEqual(set(z.namelist()), {'Host.Maps/manifest.json', 'Host.Maps/plugin.dll'})
            main.write_bytes(main.read_bytes() + b' ')
            review = self.rows()['Host.Maps']['review']
            row, = pc.scan(self.root, 'mac', 'none', [review])
            self.assertEqual(row['confirmed'], ['Examples/Maps'])
            (child/'new.json').write_bytes(b'{"custom":true}')
            protected, = pc.scan(self.root, 'mac', 'none', [review])
            self.assertTrue(protected['blocked'])
            self.assertNotIn('review', protected)
            self.assertNotIn('examples', protected)
            self.assertIn('原件不符', protected['note'])

    def test_auto_split_verified_content_pack_without_modifying_inputs(self):
        main = self.add('Bus.Host')
        (main/'config.json').write_bytes(b'{"tickets":2}')
        stop = self.add('Bus.Desert', provider='Bus.Host', folder='Bus.Host/Desert')
        proof = pc.example_digest({p.name: p for p in stop.iterdir()}, '')
        pin = pc.read_manifest(main/'manifest.json')[1], ('Desert', proof)
        paths = {p.relative_to(main): p.read_bytes() for p in main.rglob('*') if p.is_file()}
        with patch.dict(pc.BUNDLED_CONTENT, {('bus.host', '1.0'): pin}):
            for source in ('directory', 'archive'):
                if source == 'archive':
                    with zipfile.ZipFile(self.root/'Two.zip', 'w') as z:
                        for name, data in paths.items():
                            z.writestr('Bundle/Main/' + name.as_posix(), data)
                    main.rename(self.home/'original')
                for target in ('ipa', 'mac', 'windows'):
                    with self.subTest(source=source, target=target):
                        rows = self.rows(target)
                        self.assertEqual(set(rows), {'Bus.Host', 'Bus.Desert'})
                        self.assertFalse(any(r['blocked'] for r in rows.values()))
                        host, child = rows['Bus.Host'], rows['Bus.Desert']
                        self.assertEqual(child['needs'], [host['key']])
                        self.assertIn('Desert', child['path'])
                        self.assertEqual([i['kind'] for i in pc.assistance(rows.values())], ['bundle'])
                        dest = self.home/(source + target)
                        with self.assertRaisesRegex(ValueError, '前置'):
                            pc.stage(self.root, target, 'none', [child['key']], dest)
                        pc.stage(self.root, target, 'none', [host['key'], child['key']], dest)
                        with zipfile.ZipFile(dest/'Bus.Host.zip') as parent:
                            self.assertEqual(parent.read('Bus.Host/config.json'), paths[Path('config.json')])
                            self.assertFalse(any('/Desert/' in n for n in parent.namelist()))
                        with zipfile.ZipFile(dest/'Bus.Desert.zip') as station:
                            self.assertEqual(station.read('Bus.Desert/content.json'), paths[Path('Desert/content.json')])
                        only = self.home/(source + target + '-only')
                        pc.stage(self.root, target, 'none', [host['key']], only)
                        self.assertEqual([p.name for p in only.iterdir()], ['Bus.Host.zip'])
                if source == 'directory':
                    self.assertEqual(paths, {p.relative_to(main): p.read_bytes() for p in main.rglob('*') if p.is_file()})
            with zipfile.ZipFile(self.root/'Two.zip', 'a') as z:
                z.writestr('Bundle/Main/Desert/user.json', b'{}')
            self.assertTrue(self.rows()['Bus.Host']['blocked'])
            with self.assertRaisesRegex(ValueError, '不可用'):
                pc.stage(self.root, 'ipa', 'none', [host['key']], self.home/'stale')

    def test_changed_content_pack_or_unverified_host_cannot_be_auto_split(self):
        main = self.add('Bus.Host')
        stop = self.add('Bus.Desert', provider='Bus.Host', folder='Bus.Host/Desert')
        proof = pc.example_digest({p.name: p for p in stop.iterdir()}, '')
        pin = pc.read_manifest(main/'manifest.json')[1], ('Desert', proof)
        with patch.dict(pc.BUNDLED_CONTENT, {('bus.host', '1.0'): pin}):
            row = self.rows()['Bus.Host']
            (stop/'content.json').write_bytes(b'{"mine":1}')
            self.assertTrue(self.rows()['Bus.Host']['blocked'])
            with self.assertRaisesRegex(ValueError, '拆分保留'):
                pc.package_files(row, main, staging=True)
            (stop/'content.json').write_bytes(b'{}')
            (main/'manifest.json').write_bytes((main/'manifest.json').read_bytes() + b' ')
            self.assertTrue(self.rows()['Bus.Host']['blocked'])

    def test_external_dependency_protects_both_verified_and_unverified_children(self):
        for i, verified in enumerate((False, True)):
            uid, child_id = 'Host.'+str(i), 'Example.Template'+str(i)
            child = self.nested(self.add(uid), uid=child_id)
            proof = pc.example_digest({'examples/Guide/'+p.name: p for p in child.iterdir()}, 'examples/Guide/')
            pins = {(uid.lower(), '1.0'): {'examples/Guide': proof}} if verified else {}
            with patch.dict(pc.EXAMPLE_PACKS, pins):
                row = self.rows()[uid]
                previous = row['key'] if verified else row['review']
                self.add('Later.'+str(i), Dependencies=[dict(UniqueID=child_id.swapcase())])
                rows = {r['id']: r for r in pc.scan(self.root, 'ipa', 'none', [previous])}
                for key in (uid, 'Later.'+str(i)):
                    self.assertTrue(rows[key]['blocked'])
                    self.assertIn('拆分保留', rows[key]['note'])
                    self.assertNotIn('review', rows[key])
                    self.assertNotIn('examples', rows[key])
                self.assertFalse(any(i['kind'] == 'missing' for i in pc.assistance(rows.values())))
                with self.assertRaisesRegex(ValueError, '不可用'):
                    pc.stage(self.root, 'ipa', 'none', [previous], self.home/'unsafe')

    def test_review_for_non_cp_template_and_guard_for_unrelated_nested_pack(self):
        main = self.add('New.Host')
        pack = self.nested(main, 'examples/Assets', 'New.AssetTemplate', 'Asset Example')
        (pack/'content.json').rename(pack/'texture.json')
        child = json.loads((pack/'manifest.json').read_text())
        child['ContentPackFor']['UniqueID'] = 'New.Host'
        (pack/'manifest.json').write_text(json.dumps(child))
        self.assertIn('review', self.rows()['New.Host'])
        self.nested(main, 'examples/Another', 'Real.Town', 'Town')
        denied = self.rows()['New.Host']
        self.assertTrue(denied['blocked'])
        self.assertNotIn('review', denied)

    def test_real_nested_packs_must_not_disappear(self):
        cases = ['sample', 'samples', 'data', 'name', 'id', 'dll', 'config', 'deeper', 'dependency', 'reference']
        for kind in cases:
            extras = dict(Dependencies=[dict(UniqueID='Test.Example')]) if kind == 'dependency' else {}
            base = self.add('Mod.'+kind, provider='Pathoschild.ContentPatcher', **extras)
            child = self.nested(base, kind if kind in ('sample','samples','data') else 'examples/Guide',
                                'Test.Pack' if kind == 'id' else 'Test.Example',
                                'Real pack' if kind == 'name' else 'Example pack')
            if kind in ('dll','config'):
                (child/('plugin.dll' if kind=='dll' else 'config.json')).write_bytes(b'private')
            if kind == 'deeper':
                self.nested(child, 'Extra')
            if kind == 'reference':
                (base/'content.json').write_bytes(b'{"FromFile":"examples/Guide/asset.png"}')
        rows = self.rows(frameworks='cp')
        for kind in cases:
            self.assertIn('嵌套', rows['Mod.'+kind]['note'], kind)
        self.assertTrue(all(row['blocked'] and not row.get('skipped') for row in rows.values()))

    def test_zip_isolates_bad_nested_pack_without_hiding_sibling(self):
        self.archive('two.zip', [('A/', 'Broken'), ('A/examples/nested/', 'Regular'), ('B/', 'Good')])
        rows = self.rows(frameworks='cp')
        self.assertEqual(set(rows), {'Broken', 'Good'})
        self.assertIn('嵌套',rows['Broken']['note'])
        pc.stage(self.root,'ipa','cp',[rows['Good']['key']],self.stage)
        self.assertEqual([p.name for p in self.stage.iterdir()], ['Good.zip'])

    def test_assistance_merges_all_required_roots_and_keeps_manual_checks(self):
        tiles = 'Lumisteria.TilesheetsOutdoor'
        self.add('Npc', provider='Map', Dependencies=[dict(UniqueID=tiles.lower(), MinimumVersion='1.4')])
        self.add('Map', provider=tiles, Dependencies=[dict(UniqueID='Other.Needed'),
                 dict(UniqueID='Optional',IsRequired=False)])
        self.add('Third', provider='Map')
        self.add('Bad').joinpath('plugin.dll').unlink()
        self.add('SMAPI.ConsoleCommands')
        self.add('SMAPI.SaveBackup')
        rows = self.rows()
        report = pc.assistance(rows.values())
        self.assertEqual([i['kind'] for i in report], ['missing','missing','error','skip'])
        page = next(i for i in report if i['nexus'])
        self.assertEqual(page['nexus'],10448)
        self.assertIn('≥ 1.4',page['title'])
        self.assertTrue(all(name in page['detail'] for name in ('Npc','Map','Third','影响 3 项')))
        self.assertNotIn('Optional',str(report))
        self.assertTrue(all(rows[uid].get('retry') for uid in ('Map','Third','Npc')))
        self.add(tiles, '1.4')
        self.add('Other.Needed')
        fixed = self.rows()
        self.assertEqual([i['kind'] for i in pc.assistance(fixed.values())],['error','skip'])
        self.assertTrue(all(rows[k]['key']==fixed[k]['key'] and not fixed[k]['blocked'] for k in ('Map','Third','Npc')))
        pc.stage(self.root,'ipa','none',[fixed['Npc']['key'],*fixed['Npc']['needs']],self.stage)
        self.assertEqual({p.stem for p in self.stage.iterdir()}, {'Npc','Map',tiles,'Other.Needed'})

    def test_identical_zip_skipped_but_changed_duplicate_requires_review(self):
        first = self.archive('one.zip',[('Pack/','Test.Pack')])
        shutil.copyfile(first,self.root/'two.zip')
        rows = pc.scan(self.root,'ipa','cp')
        self.assertFalse(rows[0]['blocked'])
        self.assertTrue(rows[1]['skipped'])
        self.assertEqual(pc.assistance(rows)[0]['kind'],'skip')
        with zipfile.ZipFile(self.root/'two.zip','a') as z:
            z.writestr('Pack/extra.png',b'custom')
        rows = pc.scan(self.root,'ipa','cp')
        self.assertTrue(all(r['blocked'] and not r.get('skipped') for r in rows))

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

    def test_tmxl_smapi_cutoff_only_blocks_required_chain(self):
        loader = 'Platonymous.TMXLoader'
        self.add('Map', provider=loader)
        self.add('Child', Dependencies=[dict(UniqueID='Map')])
        self.add('Optional', Dependencies=[dict(UniqueID=loader, IsRequired=False)])
        base = self.add(loader.lower(), '1.24.1')
        for target in ('ipa', 'windows'):
            rows = self.rows(target)
            self.assertIn('Harmony', rows[loader.lower()]['note'])
            self.assertTrue(all(rows[k]['blocked'] for k in (loader.lower(), 'Map', 'Child')))
            self.assertFalse(rows['Optional']['blocked'])
        for v, blocked in [('1.24.3-alpha.20240226+1', True), ('1.24.3-alpha.20240227', False), ('1.24.3', False)]:
            (base/'manifest.json').write_text(json.dumps(dict(
                Name=loader, UniqueID=loader, Version=v, EntryDll='plugin.dll')))
            rows = self.rows()
            self.assertEqual(rows[loader]['blocked'], blocked, v)
            self.assertEqual(rows['Child']['blocked'], blocked, v)

    def test_auto_frameworks_follow_required_dependencies_and_stage_exact_choices(self):
        self.add('Maps', provider='Pathoschild.ContentPatcher', Dependencies=[
            dict(UniqueID='SPACECHASE0.SpaceCore', MinimumVersion='1.28.4'),
            dict(UniqueID='spacechase0.GenericModConfigMenu', IsRequired=False)])
        self.add('Town', provider='Maps')
        self.add('Menu', Dependencies=[dict(UniqueID='spacechase0.GenericModConfigMenu')])
        self.add('Bad', provider='Pathoschild.ContentPatcher', Dependencies=[dict(UniqueID='Missing')])
        for mode in ('ipa', 'windows', 'mac'):
            with self.subTest(mode=mode):
                rows = self.rows(mode, 'auto')
                self.assertEqual(rows['Maps']['frameworks'], ['cp', 'spacecore'])
                self.assertEqual(rows['Menu']['frameworks'], ['gmcm'])
                self.assertTrue(rows['Bad']['blocked'])
                self.assertNotIn('frameworks', rows['Bad'])
                selection = [rows['Town']['key'], *rows['Town']['needs']]
                codes = {code for r in rows.values() if r['key'] in selection for code in r.get('frameworks', [])}
                self.assertEqual(codes, {'cp', 'spacecore'})
                pc.stage(self.root, mode, ','.join(sorted(codes)), selection, self.home/mode)
                with self.assertRaises(ValueError):
                    pc.stage(self.root, mode, 'auto', selection, self.stage)
                self.assertTrue(self.rows(mode, 'none')['Town']['blocked'])

    def test_automatic_frameworks_preserve_local_configuration_and_version_checks(self):
        cp = 'Pathoschild.ContentPatcher'
        self.add('Pack', provider=cp)
        self.add('Newer', Dependencies=[dict(UniqueID=cp, MinimumVersion='3.0')])
        newer = self.rows(frameworks='auto')['Newer']
        self.assertTrue(newer['blocked'])
        self.assertIn('内置版本', newer['note'])
        local = self.add(cp, '2.8')
        (local/'config.json').write_text('{}')
        rows = self.rows(frameworks='auto')
        self.assertTrue(rows[cp]['config'])
        self.assertEqual(rows['Pack']['needs'], [rows[cp]['key']])
        self.assertFalse(any(r.get('frameworks') for r in rows.values()))
        self.assertTrue(rows['Newer']['blocked'])
        (local/'plugin.dll').unlink()
        self.assertTrue(self.rows(frameworks='auto')['Pack']['blocked'])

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

    def archive(self, name, packs, extra=()):
        path = self.root/name
        with zipfile.ZipFile(path, 'w', zipfile.ZIP_DEFLATED) as z:
            for prefix, uid in packs:
                manifest = dict(Name='测试 '+uid, Version='1.0', UniqueID=uid,
                                ContentPackFor={'UniqueID':'Pathoschild.ContentPatcher'})
                z.writestr(prefix+'manifest.json', json.dumps(manifest).encode('utf-8-sig'))
                z.writestr(prefix+'content.json', b'{}')
                z.writestr(prefix+'config.json', b'{"ZIP":true}')
            for n, data in extra:
                z.writestr(n, data)
        return path

    def test_visible_fish_preserves_only_its_referenced_sheet(self):
        for archive in (False, True):
            uid = 'shekurika.WaterFish'
            base = self.add(uid, '0.4.2')
            files = {'assets/.VFStatue.png': b'sheet', 'assets/statue.tmx': b'map',
                     'assets/.DS_Store': b'skip', 'assets/._.VFStatue.png': b'skip',
                     'assets/.other.png': b'skip', '.tmp/assets/.VFStatue.png': b'skip'}
            for name, data in files.items():
                (base/name).parent.mkdir(parents=True, exist_ok=True)
                (base/name).write_bytes(data)
            if archive:
                with zipfile.ZipFile(self.root/'test.zip', 'w') as z:
                    for file in base.rglob('*'):
                        if file.is_file():
                            z.write(file, file.relative_to(self.root))
                shutil.rmtree(base)
            selected = self.rows()[uid]
            target = self.home / str(archive)
            pc.stage(self.root, 'ipa', 'none', [selected['key']], target)
            with zipfile.ZipFile(target/(uid+'.zip')) as z:
                self.assertEqual(z.read(uid+'/assets/.VFStatue.png'), b'sheet')
                self.assertFalse(any(z.read(n) == b'skip' for n in z.namelist()))
            if not archive:
                shutil.rmtree(base)

    def test_direct_zip_multiple_manifests_windows_slashes_and_protected_files(self):
        self.archive('中文 打包.ZIP', [('分组\\春季\\', 'Test.A'),('分组/秋季/', 'Test.B')],
                     [('分组/春季/子目录/图.png', b'pixels'), ('分组/春季/Saves/slot', b'private'),
                      ('分组/春季/test.log', b'private'), ('__MACOSX/manifest.json', b'private')])
        rows = self.rows(frameworks='cp')
        self.assertEqual(set(rows), {'Test.A','Test.B'})
        self.assertTrue(all(r['config'] and not r['blocked'] for r in rows.values()))
        selection = [rows['Test.A']['key']]
        pc.stage(self.root, 'ipa', 'cp', selection, self.stage)
        self.assertEqual([f.name for f in self.stage.iterdir()], ['Test.A.zip'])
        with zipfile.ZipFile(self.stage/'Test.A.zip') as z:
            self.assertEqual(set(z.namelist()), {'Test.A/'+p for p in
                ['manifest.json','config.json','content.json','子目录/图.png']})
            self.assertEqual(z.read('Test.A/子目录/图.png'), b'pixels')

    def test_zip_and_folder_prefer_installed_config_and_check_dependencies(self):
        self.archive('one.zip', [('', 'Test.Pack')])
        self.assertIn('缺少', self.rows()['Test.Pack']['note'])
        base = self.add('Pathoschild.ContentPatcher')
        (base/'plugin.dll').rename(base/'PLUGin.DLL')
        pack = self.add('Test.Pack', provider='Pathoschild.ContentPatcher')
        (pack/'config.json').write_bytes(b'local')
        rows = pc.scan(self.root, 'ipa', 'none')
        self.assertEqual(sum(r['blocked'] for r in rows), 1)
        self.assertTrue(next(r for r in rows if 'archive' in r)['blocked'])
        chosen = next(r for r in rows if r['id']=='Test.Pack' and not r['blocked'])
        self.assertEqual(len(chosen['needs']), 1)
        pc.stage(self.root, 'ipa', 'none', [chosen['key'], *chosen['needs']], self.stage)
        with zipfile.ZipFile(self.stage/'Test.Pack.zip') as z:
            self.assertEqual(z.read('Test.Pack/config.json'), b'local')
        with zipfile.ZipFile(self.stage/'Pathoschild.ContentPatcher.zip') as z:
            self.assertIn('Pathoschild.ContentPatcher/plugin.dll', z.namelist())

    def test_corrupt_zip_link_duplicate_and_invalid_path_are_isolated(self):
        link = zipfile.ZipInfo('Pack/link')
        link.external_attr = 0o120777 << 16
        for n, bad in enumerate(['../outside', 'Pack/x/../secret', 'D:/other', link,
                                'Pack/CONTENT.json','Pack/content.json/x']):
            self.archive(f'{n}.zip',[('Pack/', 'Bad'+str(n))], [(bad,b'wrong')])
        (self.root/'truncated.zip').write_bytes(b'PK')
        self.archive('valid.zip', [('', 'Good.Pack')])
        rows = pc.scan(self.root, 'windows', 'cp')
        self.assertEqual(len(rows), 8)
        self.assertEqual([r['id'] for r in rows if not r['blocked']], ['Good.Pack'])
        self.assertFalse((self.home/'outside').exists())

    def test_stale_zip_and_missing_staged_mod_stop_before_append(self):
        self.archive('mix.zip', [('A/', 'A'),('B/', 'B')])
        selection = [r['key'] for r in self.rows(frameworks='cp').values()]
        with patch.object(pc, 'zip_packages', wraps=pc.zip_packages) as indexed:
            pc.stage(self.root,'ipa','cp',selection,self.stage)
            self.assertEqual(indexed.call_count, 2)  # rescan + one streaming pass for both packs
        (self.stage/'A.zip').unlink()
        product = self.home/'test.ipa'
        with zipfile.ZipFile(product,'w') as z:
            z.writestr('Payload/Game.app/Info.plist', b'base')
        old = product.read_bytes()
        with self.assertRaisesRegex(ValueError,'勾选项'):
            pc.attach(product,'ipa',self.stage,selection)
        self.assertEqual(product.read_bytes(), old)
        self.archive('mix.zip', [('A/', 'A')])
        with self.assertRaisesRegex(ValueError, '已变化'):
            pc.stage(self.root, 'ipa','cp',selection,self.home/'retry')

    def test_chinese_manifest_encoding_only_in_private_copy(self):
        for index, encoding in enumerate(['gbk', 'utf-16']):
            uid = 'Example.M' + str(index)
            data = dict(UniqueID=uid, Name='春天', Version='1.0', Description='测试星露谷',
                        ContentPackFor=dict(UniqueID='Pathoschild.ContentPatcher'))
            raw = json.dumps(data, ensure_ascii=False).encode(encoding)
            if index == 0:
                source = self.add(uid, provider='Pathoschild.ContentPatcher')/'manifest.json'
                source.write_bytes(raw)
                (source.parent/'config.json').write_bytes(b'{"a":1}\r\n')
            else:
                with zipfile.ZipFile(self.root/'中文包.zip', 'w') as z:
                    z.writestr('Manifest.json', raw)
                    z.writestr('config.json', b'{"a":1}\r\n')
                    z.writestr('content.json', b'{}')
            if not index:
                original = raw
        rows = self.rows(frameworks='cp')
        self.assertTrue(len(rows) == 2 and all(not row['blocked'] for row in rows.values()))
        pc.stage(self.root, 'ipa', 'cp', [r['key'] for r in rows.values()], self.stage)
        self.assertEqual(source.read_bytes(), original)
        for uid in rows:
            with zipfile.ZipFile(self.stage/(uid+'.zip')) as z:
                self.assertEqual(json.loads(z.read(uid+'/manifest.json').decode('utf-8'))['Name'], '春天')
                self.assertEqual(z.read(uid+'/config.json'), b'{"a":1}\r\n')
