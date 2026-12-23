"""Check the graphical Mac builder without Steam, Xcode, downloads or a system SDK."""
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
from unittest import mock
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import local_toolchain as tools, mac_environment as env, public_inputs as inputs


class MacEnvironmentTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.work = Path(scratch.name).resolve()
        self.cache = self.work / '构建缓存'
        self.runner = self.work / 'runner.py'
        shutil.copyfile(ROOT / 'packaging/mac-builder/runner.py', self.runner)
        shutil.copyfile(ROOT / 'packaging/mac-builder/naming.py', self.work / 'naming.py')

    def bundle(self, script):
        with zipfile.ZipFile(self.work / 'Source.zip', 'w') as archive:
            archive.writestr('scripts/mac_environment.py', script)
            for name in ('scripts/local_toolchain.py', 'scripts/public_inputs.py',
                         'packaging/dependencies.json', 'Vendor/lz4/source.json'):
                archive.write(ROOT / name, name)

    def command(self, action='--check'):
        return [sys.executable, '-IBu', self.runner, action, self.cache, 'mac', 'cp,gmcm']

    def test_runner_environment(self):
        self.bundle('import sys, json, os; print(json.dumps([*sys.argv[1:], os.environ["DOTNET_CLI_HOME"]]))')
        for flag in ('--check', '--prepare'):
            *args, home = json.loads(subprocess.check_output(self.command(flag)))
            self.assertEqual(args, [flag[2:], str(self.cache), 'mac', 'cp,gmcm'])
            self.assertFalse(Path(home).exists())
            self.assertFalse(self.cache.exists())

    @unittest.skipUnless(os.name == 'posix', 'macOS process groups')
    def test_cancel_prepare(self):
        self.bundle("import time; print('ready',flush=True); time.sleep(30)")
        with subprocess.Popen(self.command('--prepare'), stdout=subprocess.PIPE) as child:
            try:
                self.assertEqual(child.stdout.readline().strip(), b'ready')
                child.terminate()
                self.assertEqual(child.wait(timeout=9), 130)
            finally:
                if child.poll() is None:
                    child.kill()

    def test_selection(self):
        for value in ('', 'all', 'cp,', 'none,cp', 'gmcm,gmcm', 'unknown'):
            with self.assertRaises(ValueError):
                inputs.parse_frameworks(value)
        for count in range(4):
            for keys in itertools.combinations(inputs.FRAMEWORK_IDS, count):
                args = inputs.parse_frameworks(','.join(keys) or 'none')
                dest = self.work / str(keys)
                selected = {inputs.FRAMEWORK_IDS[key] for key in keys}
                downloads = {inputs.FRAMEWORK_PINS[k]: self.runner for k in selected}
                with mock.patch.object(inputs, 'fetch_all', return_value=downloads) as fetch:
                    inputs.stage_framework_mods(dest, self.cache, frameworks=args)
                    if keys:
                        self.assertCountEqual(fetch.call_args.args[0], downloads)
                    else:
                        fetch.assert_not_called()
                self.assertEqual({p.stem for p in (dest/'FrameworkMods').glob('*.zip')}, selected)
        with mock.patch.object(inputs, 'fetch_all', return_value={k: self.runner for k in inputs.FRAMEWORK_PINS.values()}):
            inputs.stage_framework_mods(self.work, self.cache)
            self.assertEqual({p.stem for p in (self.work/'FrameworkMods').glob('*.zip')}, set(inputs.FRAMEWORK_PINS))

    def test_check_and_repair(self):
        # An invalid unselected package must not block a build or cause any downloads.
        selected = (*inputs.MAC_INPUTS, inputs.FRAMEWORK_PINS[inputs.FRAMEWORK_IDS['cp']])
        pins = {key: ('unused', hashlib.sha256(key.encode()).hexdigest()) for key in selected}
        def repair(names, downloads):
            self.assertEqual(tuple(names), selected)
            for key in names:
                (downloads/pins[key][1]).write_bytes(key.encode())
        with mock.patch.dict(inputs.PINS, pins), mock.patch.object(env, 'mac_toolchain'), \
                mock.patch.object(env, 'apple_tools', return_value=env.item('xcode', '', 'ready', '')), \
                mock.patch.object(env, 'find_tool', return_value=self.runner) as tools_found, \
                mock.patch.object(env, 'fetch_all', side_effect=repair) as fetch, \
                mock.patch.object(env, 'setup') as setup, mock.patch('builtins.print'), \
                mock.patch.dict(os.environ):
            rows = env.evaluate(self.cache, True, ('cp',), False)
            self.assertEqual([r['id'] for r in rows], ['xcode', 'dotnet', 'sources', 'cp'])
            self.assertEqual([r['state'] for r in rows], ['ready', 'ready', 'missing', 'missing'])
            self.assertEqual(tools_found.call_args.args[0], 'dotnet')
            self.assertFalse(self.cache.exists())
            setup.assert_not_called()
            fetch.assert_not_called()
            downloads = self.cache/'downloads'
            downloads.mkdir(parents=True)
            (downloads/pins[selected[-1]][1]).write_bytes(b'invalid')
            self.assertEqual(env.evaluate(self.cache, True, ('cp',), False)[-1]['state'], 'invalid')
            self.assertTrue(all(r['state'] == 'ready' for r in env.evaluate(self.cache, True, ('cp',), True)))
            fetch.assert_called_once()
            setup.assert_called_once()

    def test_read_only_workload_probe(self):
        host = tools.MacToolchain('arm64', '27.2', '27.2', '10.0.404', '27.2.10000', 'sdk', 'node')
        packs = self.cache/'packs'
        files = [('Sdk', 'Sdk/Sdk.props'), ('Ref', 'ref/net10.0/Microsoft.iOS.dll'),
                 ('Runtime.ios', 'runtimes/ios/lib/net10.0/Microsoft.iOS.dll'),
                 ('Runtime.ios-arm64', 'runtimes/ios-arm64/lib/net10.0/Microsoft.iOS.deps.json')]
        for key, relative in files:
            file = packs/f'Microsoft.iOS.{key}.net10.0_27.2/27.2.10000'/relative
            file.parent.mkdir(parents=True)
            file.write_text('fixture')
        dotnet = self.cache/'dotnet'
        cross = packs/'Microsoft.NETCore.App.Runtime.AOT.osx-arm64.Cross.ios-arm64/10.0.15/tools/mono-aot-cross'
        cross.parent.mkdir(parents=True)
        with mock.patch.object(tools, 'tool_output', return_value=" Workload version: 10.0.404\n [ios]") as probe:
            self.assertFalse(tools.workload_ready(dotnet, host))
            probe.assert_not_called()
            cross.write_text('fixture')
            cross.chmod(0o755)
            self.assertTrue(tools.workload_ready(dotnet, host))
            probe.assert_called_once_with(dotnet, '--info', env=None)
            probe.return_value = " Workload version: 10.0.202\n [ios]"
            self.assertFalse(tools.workload_ready(dotnet, host))

    @unittest.skipUnless(os.name == 'posix', 'macOS advisory locks')
    def test_preserve_user_config(self):
        self.cache.mkdir()
        config = self.cache/'nuget.config'
        config.write_text('private')
        with mock.patch.object(tools, 'find_tool', return_value=self.runner):
            _, _, settings = tools.setup(self.cache, desktop=True, host=mock.Mock())
        self.assertEqual(config.read_text(), 'private')
        self.assertIn('nuget.org', Path(settings['RestoreConfigFile']).read_text())


if __name__ == '__main__':
    unittest.main()
