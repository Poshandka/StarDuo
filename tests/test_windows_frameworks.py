"""Windows offline kit checks. No Steam input, installed Mod folder or network required.

Set STARDUO_TEST_BUILDER to the PortableBuilder .NET 10 build's StarDuo.Builder.dll
and STARDUO_TEST_DOWNLOADS to the public SHA-named downloads cache to exercise
all eight framework selections with verified archives.
"""
import importlib.util
import itertools
import json
import os
from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest
from unittest import mock

ROOT = Path(__file__).resolve().parents[1]
spec = importlib.util.spec_from_file_location('pack', ROOT / 'desktop/pack.py')
pack = importlib.util.module_from_spec(spec)
spec.loader.exec_module(pack)
MODS = {'cp': 'Pathoschild.ContentPatcher', 'spacecore': 'spacechase0.SpaceCore',
        'gmcm': 'spacechase0.GenericModConfigMenu'}


class WindowsFrameworks(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.kit = Path(scratch.name).resolve()
        self.tools = self.kit / 'tools'
        self.tools.mkdir()
        self.cache = self.kit / 'framework-cache'

    def test_windows_build_selection(self):
        standard = self.tools / 'StarDuo.Builder.exe'
        compatible = self.tools / 'StarDuo.Builder.Win10.exe'
        standard.touch()
        self.assertEqual(pack.windows_builder(self.tools, 19045), standard)
        compatible.touch()
        for build in (19045, 21999, 22000, 26100):
            with self.subTest(build=build):
                self.assertEqual(pack.windows_builder(self.tools, build), compatible if build < 22000 else standard)

    def test_desktop_arguments(self):
        desktop = self.kit / 'desktop'
        desktop.mkdir()
        for name in ('layout', 'steam', 'content'):
            (desktop / (name + '.json')).write_text('{}')
        (self.kit / 'VERSION').write_text('1.0.0')
        game = self.kit / 'Test Game'
        game.mkdir()
        (game / 'Stardew Valley.dll').touch()
        self.cache.mkdir()
        for i, args in enumerate(([], ['--with-frameworks'], ['--frameworks', 'cp,gmcm'], ['--frameworks', 'none'],
                                  ['--frameworks', 'none', '--custom-content'])):
            output = self.kit / f'{i}.zip'
            argv = ['pack.py', '--desktop', str(game), '-o', str(output), *args]
            with mock.patch.object(pack, 'HERE', desktop), mock.patch.object(pack.sys, 'argv', argv), \
                    mock.patch.object(pack.subprocess, 'run') as run, mock.patch.object(pack, 'package') as package:
                with mock.patch("builtins.print"):
                    pack.windows_main()
                package.assert_called_once()
                self.assertEqual(package.call_args.kwargs['custom_content'], '--custom-content' in args)
                if 'none' in args:
                    run.assert_not_called()
                else:
                    run.assert_called_once()
                    cmd = run.call_args.args[0]
                    self.assertEqual(cmd[1], '--local-frameworks')
                    self.assertEqual(cmd[3:], args)
                    self.assertEqual(package.call_args.kwargs['frameworks'], cmd[2] / 'FrameworkMods')

    @unittest.skipUnless(os.getenv('STARDUO_TEST_BUILDER'), 'Set STARDUO_TEST_BUILDER to the .NET 10 builder DLL')
    def test_portable_backend(self):
        assembly = Path(os.environ['STARDUO_TEST_BUILDER']).resolve()
        for file in assembly.parent.iterdir():
            if file.suffix in ('.dll', '.json'):
                shutil.copyfile(file, self.tools / file.name)

        def cmd(*args, rc=0):
            run = subprocess.run([os.getenv('STARDUO_DOTNET', 'dotnet'), self.tools / assembly.name, *args],
                                 capture_output=True, text=True, timeout=15)
            self.assertEqual(run.returncode, rc, run.stderr)
            return run.stdout.splitlines()

        self.assertEqual(cmd('--check-frameworks', 'cp', rc=3), ['FRAMEWORK cp missing'])
        for bad in ('cp,', 'cp,bad', 'cp,cp', 'none,gmcm', '../test'):
            cmd('--check-frameworks', bad, rc=1)
        self.assertFalse(self.cache.exists())
        self.cache.mkdir()
        (self.cache / (MODS['cp'] + '.zip')).write_bytes(b'bad')
        self.assertEqual(cmd('--check-frameworks', 'cp,gmcm', rc=3), ['FRAMEWORK cp invalid', 'FRAMEWORK gmcm missing'])
        cmd('--local-frameworks', self.kit / 'none', '--frameworks', 'none')
        self.assertFalse((self.kit / 'none').exists())

        if not os.getenv('STARDUO_TEST_DOWNLOADS'):
            return
        pins = json.loads((ROOT / 'packaging/dependencies.json').read_bytes())
        for mod in MODS.values():
            source = Path(os.environ['STARDUO_TEST_DOWNLOADS']) / pins['framework-' + mod][1]
            shutil.copyfile(source, self.cache / (mod + '.zip'))
        for size in range(4):
            for keys in itertools.combinations(MODS, size):
                selection = ','.join(keys) or 'none'
                self.assertEqual(cmd('--check-frameworks', selection), [f'FRAMEWORK {k} ready' for k in keys])
                app = self.kit / selection
                cmd('--local-frameworks', app, '--frameworks', selection)
                actual = {p.name: pack.digest(p) for p in (app / 'FrameworkMods').glob('*.zip')}
                expected = {MODS[k] + '.zip': pins['framework-' + MODS[k]][1] for k in keys}
                self.assertEqual(actual, expected)


if __name__ == '__main__':
    unittest.main()
