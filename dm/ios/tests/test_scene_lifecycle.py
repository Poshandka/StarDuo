from pathlib import Path
import shutil
import subprocess
import tempfile
import unittest

REPO = Path(__file__).resolve().parents[3]


@unittest.skipUnless(shutil.which('xcrun'), 'Apple Foundation required')
class SceneLifecycleTests(unittest.TestCase):
    def test_production_callback_resource_order(self):
        source = (REPO / 'dm/ios/Sources/front_ios.m').read_text()
        start = source.index('void front_ios_focus_event(int ev) {')
        end, depth = start, 0
        for end in range(source.index('{', start), len(source)):
            depth += (source[end] == '{') - (source[end] == '}')
            if depth == 0:
                break
        callback = source[start:end + 1]
        fixture = Path(__file__).with_name('scene_lifecycle_check.m').read_text()
        with tempfile.TemporaryDirectory() as folder:
            root = Path(folder)
            unit = root / 'scene.m'
            unit.write_text(fixture.replace('/* PRODUCTION_SCENE_CALLBACK */', callback))
            executable = root / 'scene-check'
            built = subprocess.run(['xcrun', 'clang', '-fobjc-arc', str(unit), '-framework',
                                    'Foundation', '-o', str(executable)], capture_output=True, text=True)
            self.assertEqual(built.returncode, 0, built.stdout + built.stderr)
            checked = subprocess.run([str(executable)], capture_output=True, text=True)
            self.assertEqual(checked.returncode, 0, checked.stdout + checked.stderr)
            self.assertIn('active resumes LAN before guest PASS', checked.stdout)


if __name__ == '__main__':
    unittest.main()
