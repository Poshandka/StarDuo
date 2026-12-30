"""Exercise the common texture gate and its desktop callers without modifying Steam."""
import os
from pathlib import Path
import shutil
import struct
import subprocess
import tempfile
import unittest
from unittest import mock

from desktop import pack
from scripts import game_icons

ROOT = Path(__file__).resolve().parents[1]


class CustomContent(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name).resolve()
        self.game = self.root/'测试 Steam'
        self.content = self.game/'Content'
        self.content.mkdir(parents=True)
        self.art = self.content/'Portraits/Farmer.xnb'
        self.art.parent.mkdir()
        self.art.write_bytes(b'original')
        name = self.art.relative_to(self.game).as_posix()
        self.catalog = dict(contentFiles=1, contentSHA256=pack.tree_hash({name: pack.digest(self.art)}))

    def test_strict_default_and_custom_desktop_staging(self):
        with mock.patch.object(pack.subprocess, 'run') as run:
            pack.copy_content(self.content, self.root/'stock', self.catalog, False, True)
            self.art.write_bytes(b'replaced')
            with self.assertRaisesRegex(ValueError, 'Steam Content'):
                pack.copy_content(self.content, self.root/'strict', self.catalog, False, False)
            run.assert_not_called()
            for mac, name in ((False, 'StarDuo.Builder.exe'), (True, 'StarDuo.Builder')):
                dest = self.root/name
                pack.copy_content(self.content, dest, self.catalog, mac, True)
                run.assert_called_once_with([ROOT/'tools'/name, '--check-custom-content', dest], check=True)
                run.reset_mock()
                self.assertEqual((dest/self.art.relative_to(self.game)).read_bytes(), b'replaced')
            run.side_effect = subprocess.CalledProcessError(1, 'texture check')
            with self.assertRaises(subprocess.CalledProcessError):
                pack.copy_content(self.content, self.root/'bad', self.catalog, False, True)
        self.assertEqual(self.art.read_bytes(), b'replaced')

    def test_change_during_desktop_validation_aborts(self):
        self.art.write_bytes(b'first')
        dest = self.root/'staging'
        with mock.patch.object(pack.subprocess, 'run', side_effect=lambda *a, **kw: self.art.write_bytes(b'second')):
            with self.assertRaisesRegex(ValueError, 'changed during packaging'):
                pack.copy_content(self.content, dest, self.catalog, True, True)
        self.assertEqual((dest/self.art.relative_to(self.game)).read_bytes(), b'first')
        self.assertEqual(self.art.read_bytes(), b'second')

    def test_custom_desktop_keeps_program_and_structure_checks(self):
        program = self.game/'Stardew Valley.dll'
        program.write_bytes(b'unsupported')
        stock = {'windows': dict(files=[program.name], sha256='0'*64)}
        with mock.patch.object(pack.subprocess, 'run') as run:
            with self.assertRaisesRegex(ValueError, 'Steam file verification'):
                pack.package('windows', self.game, self.content, self.root/'runtime',
                             self.root/'stage', stock, self.catalog, custom_content=True)
            extra = self.content/'backup.xnb'
            extra.write_bytes(b'backup')
            with self.assertRaisesRegex(ValueError, 'Steam Content'):
                pack.copy_content(self.content, self.root/'extra', self.catalog, False, True)
            extra.unlink()
            self.art.unlink()
            with self.assertRaisesRegex(ValueError, 'Steam Content'):
                pack.copy_content(self.content, self.root/'missing', self.catalog, True, True)
            if os.name != 'nt':
                self.art.symlink_to(program)
                with self.assertRaisesRegex(ValueError, 'linked'):
                    pack.copy_content(self.content, self.root/'link', self.catalog, True, True)
            run.assert_not_called()
        self.assertEqual(program.read_bytes(), b'unsupported')
        self.assertFalse((self.root/'stage/desktop.zip').exists())

    @unittest.skipUnless(all(os.getenv(k) for k in ('STARDUO_ICON_NODE', 'STARDUO_ICON_XNB',
                          'STARDUO_ICON_CONTENT', 'STARDUO_TEST_BUILDER')), 'Requires the offline Steam fixtures')
    def test_local_custom_textures(self):
        # Use independent copies, including the program that supplies the embedded file index.
        tools = self.root/'tools'
        tools.mkdir()
        builder = Path(os.environ['STARDUO_TEST_BUILDER'])
        for file in builder.parent.iterdir():
            if file.suffix in ('.dll', '.json'):
                shutil.copyfile(file, tools/file.name)
        local = self.root/'local'
        local.mkdir()
        node = local/('node.exe' if os.name == 'nt' else 'node')
        shutil.copy(os.environ['STARDUO_ICON_NODE'], node)
        shutil.copytree(os.environ['STARDUO_ICON_XNB'], local/'xnb')
        shutil.copyfile(ROOT/'scripts/custom_content.mjs', local/'custom_content.mjs')
        stock = Path(os.environ['STARDUO_ICON_CONTENT'])
        index = (ROOT/'packaging/windows-gui/SteamContent.txt').read_text().splitlines()
        for line in index:
            name = line.split(' ', 2)[2]
            (self.content/name).parent.mkdir(exist_ok=True, parents=True)
            shutil.copyfile(stock/name, self.content/name)
        self.art.unlink()

        def check(count=None):
            result = subprocess.run([os.getenv('STARDUO_DOTNET', 'dotnet'), tools/builder.name,
                                     '--check-custom-content', self.game], capture_output=True, timeout=90)
            if count is None:
                self.assertNotEqual(result.returncode, 0)
                return result.stderr
            self.assertEqual(result.returncode, 0, result.stderr)
            self.assertEqual(result.stdout.strip(), f'Custom textures: {count}'.encode())

        check(0)
        changed = {'Characters/Abigail_Winter.xnb': 'Characters/Emily_Winter.xnb',
                   'Portraits/Abigail.xnb': 'Portraits/Haley.xnb',
                   'Maps/townInterior.xnb': 'Maps/townInterior.zh-CN.xnb'}
        for name, source in changed.items():
            self.assertNotEqual(pack.digest(stock/name), pack.digest(stock/source))
            shutil.copyfile(stock/source, self.content/name)
        same = next(iter(changed))
        self.assertEqual((self.content/same).stat().st_size, (stock/same).stat().st_size)
        check(3)

        # Synthetic, uncompressed RGBA XNB, wider and taller than the standard logo.
        reader = b'Microsoft.Xna.Framework.Content.Texture2DReader'
        def logo(width, height):
            rgba = b'\x20\x10\x08\xff'*(width*height)
            body = bytes([1, len(reader)]) + reader + b'\0'*5 + b'\1'
            body += struct.pack('<5I', 0, width, height, 1, len(rgba)) + rgba
            return b'XNBw\5\0' + struct.pack('<I', 10+len(body)) + body
        title = self.content/'LooseSprites/yellowLettersLogo.xnb'
        title.write_bytes(logo(228, 104))
        original = game_icons.title_icon(node, local/'xnb', self.content)
        expanded = logo(240, 120)
        title.write_bytes(expanded)
        check(4)
        self.assertEqual(original, game_icons.title_icon(node, local/'xnb', self.content, custom_content=True))
        self.assertEqual(title.read_bytes(), expanded)
        bad = {'Maps/Farm.xnb': expanded, 'ContentHashes.json': b'{}',
               'Animals/Pig.xnb': (stock/'Maps/Farm.xnb').read_bytes(),
               'Characters/Abigail.xnb': expanded[:-1], 'Data/Objects.xnb': expanded}
        for name, payload in bad.items():
            self.assertTrue((self.content/name).is_file())
            (self.content/name).write_bytes(payload)
        error = check()
        for name, payload in bad.items():
            self.assertIn(name.encode(), error)
            self.assertEqual((self.content/name).read_bytes(), payload)
        for name, source in changed.items():
            self.assertNotIn(name.encode(), error)
            self.assertEqual(pack.digest(self.content/name), pack.digest(stock/source))
