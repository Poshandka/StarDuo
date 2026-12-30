"""Synthetic farms only. Never access a user's save directory."""
import json
import os
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
import zipfile

from scripts import pc_saves as saves


class FarmTests(unittest.TestCase):
    def setUp(self):
        temp = tempfile.TemporaryDirectory()
        self.addCleanup(temp.cleanup)
        self.root = Path(temp.name)
        self.farms = self.root/'农场 Saves'

    def farm(self, slot='星 月_100', uid=10):
        path = self.farms/slot
        path.mkdir(parents=True)
        fields = f'<name>星月</name><farmName>云朵</farmName><UniqueMultiplayerID>{uid}</UniqueMultiplayerID>'
        (path/slot).write_text(f'<SaveGame><player>{fields}</player><gameVersion>1.6.15.100</gameVersion></SaveGame>')
        (path/'SaveGameInfo').write_text(f'<Farmer>{fields}</Farmer>')
        return path

    def test_scan_selection_and_archive(self):
        self.assertEqual(saves.scan(self.farms), [])
        farm = self.farm()
        (farm/'spacecore-serialization.json').write_text('{}')
        (farm/'secret.txt').write_text('do not carry')
        (farm/'SaveGameInfo_old').write_text('previous')
        self.farm('Other_200', 20)
        self.farm('not-a-slot')
        rows = saves.scan(self.farms)
        self.assertEqual(len(rows), 2)
        self.assertFalse(any(r['blocked'] for r in rows))
        before = {p: (p.read_bytes(), p.stat().st_mtime_ns) for p in self.farms.rglob('*') if p.is_file()}
        ids = [r['key'] for r in rows if r['id'] == farm.name]
        stage = self.root/'stage'
        saves.stage(self.farms, ids, stage)
        for target, base, launcher in [('ipa', 'Payload/Stardew.app/', 'Info.plist'),
                                       ('windows', 'Stardew/', 'Stardew.exe')]:
            archive = self.root/target
            with zipfile.ZipFile(archive, 'x') as z:
                z.writestr(base+launcher, b'fixture')
            saves.attach(archive, target, stage, ids)
            with zipfile.ZipFile(archive) as z:
                self.assertEqual(len(z.namelist()), 4)
                for name in (farm.name, 'SaveGameInfo', 'spacecore-serialization.json'):
                    self.assertEqual(z.read(base+'BundledSaves/'+farm.name+'/'+name), (farm/name).read_bytes())
            with self.assertRaises(ValueError):
                saves.attach(archive, target, stage, ids)
        self.assertEqual(before, {p: (p.read_bytes(), p.stat().st_mtime_ns)
                                  for p in self.farms.rglob('*') if p.is_file()})

    def test_reject_invalid_farms_and_stale_choices(self):
        f = self.farm()
        selected = [saves.scan(self.farms)[0]['key']]
        (f/'SaveGameInfo').unlink()
        (self.farm('Error_2')/'Error_2').write_text('<SaveGame>')
        (self.farm('Mismatch_3')/'SaveGameInfo').write_text(
            '<Farmer><name>星月</name><UniqueMultiplayerID>5</UniqueMultiplayerID></Farmer>')
        (self.farm('Bad_4')/'SaveGameInfo').write_text('<!DOCTYPE Farmer><Farmer><name>星月</name></Farmer>')
        (self.farm('Newer_5')/'SaveGameInfo').write_text(
            '<Farmer><name>星月</name><gameVersion>1.7.0</gameVersion></Farmer>')
        if os.name != 'nt':
            (self.farms/'Link_6').symlink_to(f)
            g = self.farm('Link_7')
            (g/'SaveGameInfo').unlink()
            (g/'SaveGameInfo').symlink_to(f/f.name)
        self.assertTrue(all(row['blocked'] for row in saves.scan(self.farms)))
        with self.assertRaises(ValueError):
            saves.stage(self.farms, selected, self.root/'staging')
        self.assertFalse((self.root/'staging').exists())

    def test_windows_helper_and_output_guard(self):
        self.farm()
        self.farm('Second_123')
        args = [sys.executable, '-IB', saves.__file__]
        rows = json.loads(subprocess.check_output([*args, 'scan', self.farms, 'ipa', 'none']))
        choices = [r['key'] for r in rows]
        self.assertEqual(len(choices), 2)
        subprocess.run([*args, 'stage', self.farms, 'ipa', 'none', self.root/'stage'],
                       input=json.dumps(choices).encode(), check=True)
        self.assertEqual(len(list((self.root/'stage').iterdir())), 2)
        with self.assertRaises(ValueError):
            saves.stage(self.farms, choices, self.farms/'output')
        self.assertFalse((self.farms/'output').exists())
