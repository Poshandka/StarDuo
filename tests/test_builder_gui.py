"""Exercise the Mac launch adapter without Steam, Xcode, network or signing material."""
import json
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
VERSION = (ROOT / 'VERSION').read_text().strip()

FAKE = """
import os, sys
from pathlib import Path
args = sys.argv[1:]
assert Path(args[0]).name == "星露谷 & $0"
assert args[1] == '--cache'
assert args[3] == '-o'
assert os.getenv('STARDUO_GUI_PROGRESS') == '1'
assert Path(os.environ['TMPDIR']).is_dir()
with Path(args[4]).open('x') as f:
    f.write(' '.join(args[5:]) or 'full')
"""


class BuilderTests(unittest.TestCase):
    def setUp(self):
        scratch = tempfile.TemporaryDirectory()
        self.addCleanup(scratch.cleanup)
        self.work = Path(scratch.name).resolve()
        self.game = self.work / "星露谷 & $0"
        self.game.mkdir()
        self.cache = self.work / 'cache'
        self.runner = self.work / 'runner.py'
        shutil.copyfile(ROOT / 'packaging/mac-builder/runner.py', self.runner)
        shutil.copyfile(ROOT / 'packaging/mac-builder/naming.py', self.work / 'naming.py')
        self.recipe(FAKE)

    def recipe(self, code):
        with zipfile.ZipFile(self.work / 'Source.zip', 'w') as archive:
            archive.writestr('VERSION', VERSION + '\n')
            archive.writestr('starduo.py', code)

    def command(self, target='ipa', dest=None):
        return [sys.executable, '-IBu', self.runner, self.game, dest or self.work, self.cache, target]

    def test_delivery(self):
        old = self.work / f'Stardew-{VERSION}.ipa'
        old.write_text('original')
        for target, name, flag in [('ipa', ' (2).ipa', 'full'), ('mac', '-Mac.zip', '--desktop')]:
            result = subprocess.check_output(self.command(target))
            path = self.work / (f'Stardew-{VERSION}' + name)
            self.assertEqual(Path(json.loads(result)['complete']), path)
            self.assertEqual(path.read_text(), flag)
            self.assertFalse(list(self.cache.glob('builder-*')))
        self.assertEqual(old.read_text(), 'original')

    def test_forward_framework_selection(self):
        for target, keys, prefix in [('ipa', 'cp,spacecore', ''), ('mac', 'none', '--desktop ')]:
            result = subprocess.check_output([*self.command(target), '--frameworks', keys])
            self.assertEqual(Path(json.loads(result)['complete']).read_text(), prefix + '--frameworks ' + keys)

    def test_unsupported_target_is_rejected_before_launch(self):
        task = subprocess.run(self.command('update'), capture_output=True)
        self.assertEqual(task.returncode, 2)
        self.assertFalse(self.cache.exists())
        self.assertFalse(list(self.work.glob('*.ipa')))

    def test_reject_game_folder(self):
        task = subprocess.run(self.command(dest=self.game), capture_output=True)
        self.assertNotEqual(task.returncode, 0)
        self.assertFalse(list(self.game.iterdir()))

    def test_failure(self):
        for code in ['raise SystemExit(6)', 'pass', FAKE.replace("f.write(' '.join(args[5:]) or 'full')", "pass")]:
            self.recipe(code)
            task = subprocess.run(self.command(), capture_output=True)
            self.assertNotEqual(task.returncode, 0)
            self.assertNotIn(b'complete', task.stdout)

    def test_cancel(self):
        self.recipe("import time; print('ready',flush=True); time.sleep(30)")
        with subprocess.Popen(self.command(), stdout=subprocess.PIPE) as child:
            try:
                self.assertEqual(child.stdout.readline().strip(), b'ready')
                child.terminate()
                self.assertEqual(child.wait(timeout=9), 130)
            finally:
                if child.poll() is None:
                    child.kill()
        self.assertFalse(list(self.cache.glob('builder-*')))


if __name__ == '__main__':
    unittest.main()
