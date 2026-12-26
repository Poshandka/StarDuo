"""Check the regression runner without starting another suite or a compiler."""
from contextlib import redirect_stdout
import hashlib
import io
from pathlib import Path
import subprocess
import sys
import tempfile
import unittest
from unittest.mock import patch

sys.path.insert(0, str(Path(__file__).resolve().parents[1]))
from tools import regress


class RegressionTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.base = Path(tmp.name).resolve()

    def test_suites_and_frame_cases(self):
        self.assertEqual(regress.check_names('quick'), ('PythonTests',))
        self.assertEqual(regress.check_names('core'), ('PythonTests', *regress.PROJECTS))
        self.assertNotIn('MapTileChecks', regress.check_names('core'))
        self.assertEqual(regress.frame_cases('case "voices":\n  case "probe-hit":'), ['voices', 'probe-hit'])
        for code in ('', 'case "a":\ncase "a":'):
            with self.assertRaises(ValueError):
                regress.frame_cases(code)

    def test_new_output_only_outside_checkout(self):
        checkout = self.base / 'checkout'
        checkout.mkdir()
        link = self.base / 'link'
        link.symlink_to(checkout, target_is_directory=True)
        with patch.object(regress, 'ROOT', checkout):
            for path in (checkout, checkout / 'new', link / 'new'):
                with self.assertRaises(ValueError):
                    regress.new_output(path)
            self.assertEqual(list(checkout.iterdir()), [])
            out = regress.new_output(self.base / 'report')
            with self.assertRaises(FileExistsError):
                regress.new_output(out)

    def test_cache_preserved_and_private_inputs_disabled(self):
        with patch.dict(regress.os.environ, NUGET_PACKAGES='existing', STARDUO_TEST_BUILDER='private'):
            env = regress.environment(self.base)
            self.assertNotIn('STARDUO_TEST_BUILDER', env)
            self.assertEqual(env['NUGET_PACKAGES'], 'existing')
            self.assertEqual(Path(env['TMPDIR']), self.base / 'tmp')
            self.assertEqual(env['NuGetAudit'], 'false')

    def test_fixtures_required_when_requested(self):
        with patch.dict(regress.os.environ, {}, clear=True), self.assertRaisesRegex(ValueError, 'STARDUO_ICON_NODE'):
            regress.environment(self.base, local=True)

    def test_missing_sdk_and_timeout_are_failures_with_logs(self):
        for name, error in [('DesktopModChecks', FileNotFoundError('missing dotnet')),
                            ('PythonTests', subprocess.TimeoutExpired('python3', 1))]:
            with redirect_stdout(io.StringIO()), patch.object(regress, 'run_command', side_effect=error):
                result = regress.run_check(name, 'dotnet', self.base, {})
            self.assertEqual(result['status'], 'failed')
            log = (self.base / result['log']).read_bytes()
            self.assertIn(str(error).encode(), log)
            self.assertEqual(result['sha256'], hashlib.sha256(log).hexdigest())

    def test_empty_and_incomplete_discovery_fail(self):
        for output in ('Ran 0 tests in 0s', 'Ran 1 test in 0s\nOK (skipped=1)', 'Ran 1 test in 0s'):
            with self.subTest(output=output), (self.base / 'log').open('w+') as log:
                log.write(output)
                with patch.object(regress, 'run_command'), self.assertRaises(ValueError):
                    regress.python_tests({}, log)


if __name__ == '__main__':
    unittest.main()
