"""Mac adapter contract tests. No Steam files, network access or signing identity required."""
import hashlib
import itertools
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
NAMES = {'cp': 'Pathoschild.ContentPatcher', 'spacecore': 'spacechase0.SpaceCore',
         'gmcm': 'spacechase0.GenericModConfigMenu'}
VERSION = (ROOT/'VERSION').read_text().strip()


def write(path, contents, executable=False):
    path.parent.mkdir(parents=True, exist_ok=True)
    path.write_text(contents)
    if executable:
        path.chmod(0o700)


@unittest.skipUnless(sys.platform == 'darwin', 'Uses built-in macOS commands')
class OfflineTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.cache = self.root/'独立 缓存'
        self.kit = self.root/'kit'
        self.game = self.root/'游戏 & $0'/'Farm.app'/'Contents'
        self.runner = self.root/'offline.py'
        for name in ('naming.py', 'offline.py'):
            shutil.copyfile(ROOT/'packaging/mac-builder'/name, self.root/name)
        for name in ('VERSION', 'APP_BUILD'):
            write(self.kit/name, (ROOT/name).read_text())
        self.pins = {'framework-' + mod: ['https://invalid.example/no-network', hashlib.sha256(key.encode()).hexdigest()]
                     for key, mod in NAMES.items()}
        with zipfile.ZipFile(self.root/'Source.zip', 'w') as z:
            for name in ('scripts/public_inputs.py', 'scripts/local_toolchain.py', 'Vendor/lz4/source.json',
                         'package_full_ipa.py', 'VERSION', 'APP_BUILD'):
                z.write(ROOT/name, name)
            z.writestr('packaging/dependencies.json', json.dumps(self.pins))
            game = (ROOT/'build_full_ipa.py').read_text()
            z.writestr('build_full_ipa.py', game + '\nSUPPORTED_SHA256 = ' + repr(hashlib.sha256(b'game').hexdigest()))
        write(self.game/'MacOS/Stardew Valley.dll', 'game')
        write(self.game/'Resources/Content/Maps/Farm.xnb', 'fixture')
        for file in ('ios-host.zip', 'local/build_stardew_wiki.mjs', 'local/stardew_wiki_guide.mjs',
                     'local/xml_reader_names.py', 'local/xnb/dist/core/xnb-core.module.js', 'desktop/steam.json',
                     'desktop/content.json', 'desktop/runtime/StarDuo', 'desktop/runtime/StarDuoCompanion/libStarDuoRemote.dylib'):
            write(self.kit/file, '{}')
        write(self.kit/'local/node', '#!/bin/sh\nexit 1', True)
        self.builder = self.kit/'tools/StarDuo.Builder'
        write(self.builder, '''#!/bin/sh
set -eu
test -x "$STARDUO_OFFLINE_PYTHON"
test -f "$1/MacOS/Stardew Valley.dll"
test "$2" = '--output'
test "$4" = '--frameworks'
echo "$5" > "$3"
test "$#" -eq 5
ls -1 "$STARDUO_OFFLINE_FRAMEWORKS" >> "$3"
''', True)
        write(self.kit/'desktop/pack.py', '''
def package(platform,game,content,runtime,work,stock,catalog,*,icon,frameworks,saves=None):
    assert platform == 'mac'
    assert game.parent == content.parent.parent
    assert icon == content.parent/'App.icns'
    result = ' '.join(sorted(p.name for p in frameworks.iterdir())) if frameworks else 'none'
    if saves is not None:
        result += ' ' + ' '.join(sorted(p.name for p in saves.iterdir()))
    (work/'desktop.zip').write_text(result)
''')
        self.env = dict(os.environ, STARDUO_OFFLINE_KIT=str(self.kit))

    def prepare_cache(self):
        for key, mod in NAMES.items():
            write(self.cache/'downloads'/self.pins['framework-' + mod][1], key)

    def call(self, *args, ok=True):
        p = subprocess.run([sys.executable, '-IBu', self.runner, *args], env=self.env,
                           capture_output=True, text=True, timeout=10)
        self.assertEqual(p.returncode == 0, ok, p.stdout + p.stderr)
        self.assertNotIn('Downloading', p.stdout)
        return json.loads(p.stdout.splitlines()[-1]) if ok else p.stderr

    def build(self, mode, keys, dest=None, ok=True):
        result = self.call(self.game.parent.parent, dest or self.root, self.cache, mode,
                           '--frameworks', keys, ok=ok)
        return Path(result['complete']) if ok else result

    def test_no_network_on_cache_miss(self):
        self.assertTrue(self.call('--check', self.cache, 'mac', 'none')['ready'])
        report = self.call('--check', self.cache, 'ipa', 'cp')
        self.assertFalse(self.cache.exists())
        self.assertEqual(report['items'][-1]['state'], 'missing')
        self.assertIn('Content Patcher', self.build('ipa', 'cp', ok=False))
        self.prepare_cache()
        path = self.cache/'downloads'/self.pins['framework-' + NAMES['cp']][1]
        write(path, 'corrupt')
        self.assertEqual(self.call('--check', self.cache, 'ipa', 'cp')['items'][-1]['state'], 'invalid')
        self.assertIn('Content Patcher', self.build('mac', 'cp', ok=False))
        self.assertTrue(self.call('--prepare', self.cache, 'ipa', 'gmcm')['ready'])
        self.assertEqual(path.read_text(), 'corrupt')
        self.assertFalse(list(self.cache.glob('offline-run-*')))

    def test_mode_specific_tools_and_versions(self):
        self.builder.unlink()
        self.assertFalse(self.call('--check', self.cache, 'ipa', 'none')['ready'])
        self.assertTrue(self.call('--check', self.cache, 'mac', 'none')['ready'])
        write(self.kit/'APP_BUILD', '1')
        self.assertFalse(self.call('--check', self.cache, 'mac', 'none')['ready'])

    def test_both_outputs_and_all_checkboxes(self):
        self.prepare_cache()
        previous = self.root/('Stardew-' + VERSION + '.ipa')
        write(previous, 'previous')
        for size in range(4):
            for keys in itertools.combinations(NAMES, size):
                option = ','.join(keys) or 'none'
                mods = sorted(NAMES[k]+'.zip' for k in keys)
                self.assertEqual(self.build('ipa', option).read_text().splitlines(), [option, *mods])
                self.assertEqual(self.build('mac', option).read_text(), ' '.join(mods) or 'none')
        self.assertEqual(previous.read_text(), 'previous')
        self.assertFalse(list(self.cache.glob('offline-run-*')))

    def test_automatic_scan_matches_windows_inventory_and_stages_only_required_framework(self):
        for helper in ('pc_mods.py', 'pc_saves.py'):
            shutil.copyfile(ROOT/'scripts'/helper, self.root/helper)
        mods = self.game/'MacOS/Mods'
        pack = mods/'Garden'
        write(pack/'manifest.json', json.dumps(dict(Name='Garden', Version='1.0', UniqueID='Test.Garden',
            ContentPackFor=dict(UniqueID=NAMES['cp']),
            Dependencies=[dict(UniqueID=NAMES['gmcm'], IsRequired=False)])))
        write(pack/'content.json', '{}')
        scan = self.call('--scan-pc', self.game, 'mac', 'auto', self.root/'Saves')
        inventory = subprocess.run([sys.executable, '-IB', self.root/'pc_mods.py', 'inventory',
            mods, 'windows', 'auto', '--confirmed'], input=b'[]', capture_output=True, check=True)
        self.assertEqual(json.loads(inventory.stdout), dict(mods=scan['mods'], issues=[]))
        row, = scan['mods']
        self.assertEqual(row['frameworks'], ['cp'])
        self.assertFalse(self.cache.exists())
        plan = self.root/'selection.json'
        write(plan, json.dumps([row['key']]))
        self.prepare_cache()
        result = self.call(self.game, self.root, self.cache, 'mac', '--pc-mods', plan,
                           '--frameworks', ','.join(row['frameworks']))
        self.assertEqual(Path(result['complete']).read_text(), NAMES['cp'] + '.zip Test.Garden.zip')

    def test_confirm_only_the_reviewed_example(self):
        for helper in ('pc_mods.py', 'pc_saves.py'):
            shutil.copyfile(ROOT/'scripts'/helper, self.root/helper)
        host = self.game/'Mods'/'Host'
        child = host/'example'
        for path, uid, name in [(host, 'Test.Host', 'Pack'), (child, 'Test.Demo', 'An example')]:
            write(path/'manifest.json', json.dumps(dict(Name=name, Version='1.0', UniqueID=uid,
                ContentPackFor=dict(UniqueID='Pathoschild.ContentPatcher'))))
            write(path/'content.json', '{}')
        args = ('--scan-pc', self.game, 'mac', 'cp', self.root/'Saves')
        before = self.call(*args)
        self.assertEqual(before['issues'][0]['kind'], 'review')
        token = before['issues'][0]['review']
        self.assertTrue(before['mods'][0]['blocked'])
        after = self.call(*args, token)
        self.assertEqual(after['issues'], [])
        self.assertNotIn('示例', after['mods'][0]['note'])
        self.assertEqual(after['mods'][0]['key'], token)
        write(child/'content.json', '{"test":1}')
        self.assertTrue(self.call(*args, token)['mods'][0]['blocked'])

    def test_scan_and_bundle_selected_farms(self):
        for helper in ('pc_mods.py', 'pc_saves.py'):
            shutil.copyfile(ROOT/'scripts'/helper, self.root/helper)
        saves = self.root/'自选 Saves'
        for slot in ('阿星_10', 'Summer_20', 'Broken_30'):
            write(saves/slot/slot, '<SaveGame><player><name>Star</name></player></SaveGame>')
            if slot != 'Broken_30':
                write(saves/slot/'SaveGameInfo', '<Farmer><name>Star</name></Farmer>')
        scan = self.call('--scan-pc', self.game, 'mac', 'none', saves)
        self.assertEqual(scan['mods'], [])
        self.assertEqual(scan['issues'], [])
        example = self.game/'MacOS/Mods/Locations/manifest.json'
        write(example, json.dumps(dict(Name='Locations', UniqueID='Test.Locations', Version='1.0',
                                       ContentPackFor=dict(UniqueID='Lumisteria.TilesheetsOutdoor'))))
        report = self.call('--scan-pc', self.game, 'ipa', 'none', saves)
        self.assertEqual(report['issues'][0]['nexus'], 10448)
        self.assertTrue(report['mods'][0]['retry'])
        self.assertEqual(report['saves'], scan['saves'])
        usable = {r['id']: r['key'] for r in scan['saves'] if not r['blocked']}
        self.assertEqual(set(usable), {'阿星_10', 'Summer_20'})
        plan = self.root/'save-choices.json'
        write(plan, json.dumps([usable['阿星_10']]))
        options = ('--saves', saves, plan)
        result = self.call(self.game, self.root, self.cache, 'mac', *options)
        self.assertEqual(Path(result['complete']).read_text(), 'none 阿星_10')
        self.assertEqual(self.build('mac', 'none').read_text(), 'none')
        self.call(self.game, saves, self.cache, 'mac', *options, ok=False)
        (saves/'阿星_10/SaveGameInfo').unlink()
        self.call(self.game, self.root, self.cache, 'ipa', *options, ok=False)
        self.assertFalse(list(self.root.glob('*.ipa')))

    def test_rejections(self):
        for option in ('cp,cp', 'cp,none', '../cache'):
            self.build('mac', option, ok=False)
        self.build('ipa', 'none', dest=self.game, ok=False)
        write(self.game/'MacOS/Stardew Valley.dll', 'modified')
        self.build('ipa', 'none', ok=False)
        self.assertFalse(list(self.root.glob('*.ipa')))

    def test_automatic_textures_have_no_manual_override(self):
        for target in ('ipa', 'mac'):
            self.call(self.game, self.root, self.cache, target, '--custom-content', ok=False)
        write(self.game/'MacOS/Stardew Valley.dll', 'modified')
        for target in ('ipa', 'mac'):
            error = self.call(self.game, self.root, self.cache, target, ok=False)
            self.assertIn('原版 Steam', error)

    def test_cancel_worker(self):
        write(self.builder, '#!/bin/sh\necho running\nsleep 30\n', True)
        command = [sys.executable, '-IBu', self.runner, self.game, self.root, self.cache, 'ipa']
        with subprocess.Popen(command, env=self.env, stdout=subprocess.PIPE) as process:
            try:
                self.assertIn(b'IPA', process.stdout.readline())
                self.assertEqual(process.stdout.readline().strip(), b'running')
                process.terminate()
                self.assertEqual(process.wait(timeout=8), 130)
                self.assertEqual(process.stdout.read(), b'')
            finally:
                if process.poll() is None:
                    process.kill()
        self.assertFalse(list(self.cache.glob('offline-run-*')))
        self.assertFalse(list(self.root.glob('*.ipa')))


if __name__ == '__main__':
    unittest.main()
