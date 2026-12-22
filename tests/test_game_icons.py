"""The portable and source IPA builders must use identical opaque icon pixels."""
import os
from pathlib import Path
import shutil
import struct
import subprocess
import sys
import tempfile
import unittest
import zlib

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import game_icons as icons


def pixels(path, size):
    data = path.read_bytes()
    assert data[:8] == icons.PNG
    assert data[16:29] == struct.pack('>IIBBBBB', size, size, 8, 2, 0, 0, 0)
    raw = zlib.decompress(data[data.index(b'IDAT')+4:])
    stride = 3*size+1
    assert len(raw) == stride*size
    assert not any(raw[::stride])
    return b''.join(raw[i+1:i+stride] for i in range(0, len(raw), stride))


class GameIcons(unittest.TestCase):
    def test_portable_custom_icon_matches_source_and_strips_metadata(self):
        top, bottom = b'\x00\x34\xff', b'\xed\x55\x01'
        rgb = top*(1024*512) + bottom*(1024*512)
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            script = root/'local/game_icons.py'
            script.parent.mkdir()
            shutil.copyfile(icons.__file__, script)
            artwork = root/'AppIcon.png'
            marker = b'tEXtComment\0private comment'
            metadata = struct.pack('>I', len(marker)-4)+marker+struct.pack('>I', zlib.crc32(marker))
            data = icons.encode(rgb, 1024)
            artwork.write_bytes(data[:-12]+metadata+data[-12:])
            self.assertEqual(icons.read_png(artwork), rgb)
            subprocess.run([sys.executable, '-IB', script, 'unused', 'unused', 'unused', root], check=True)
            self.assertEqual(set(icons.SIZES), {120, 152, 167, 180})
            for size, name in icons.SIZES.items():
                with self.subTest(name=name):
                    target = root/name
                    self.assertNotIn(b'private comment', target.read_bytes())
                    self.assertEqual(icons.scaled(rgb, size), target.read_bytes())
                    image = pixels(target, size)
                    self.assertEqual(image[:3*size], top*size)
                    self.assertEqual(image[-3*size:], bottom*size)

    def test_reject_wrong_size_and_bad_crc(self):
        with tempfile.TemporaryDirectory() as scratch:
            path = Path(scratch)/'AppIcon.png'
            path.write_bytes(icons.encode(b'\0'*12, 2))
            with self.assertRaises(ValueError):
                icons.read_png(path)
            path.write_bytes(icons.encode(b'\0'*(1024*1024*3), 1024)[:-1]+b'\0')
            with self.assertRaises(ValueError):
                icons.read_png(path)

    @unittest.skipUnless(all(os.environ.get('STARDUO_ICON_'+key) for key in ('NODE','XNB','CONTENT')),
                         'Set STARDUO_ICON_NODE, STARDUO_ICON_XNB and STARDUO_ICON_CONTENT for local Steam input')
    def test_local_steam_portable_entry_matches_source(self):
        inputs = [os.environ['STARDUO_ICON_'+key] for key in ('NODE','XNB','CONTENT')]
        with tempfile.TemporaryDirectory() as scratch:
            root = Path(scratch)
            script = root/'local/game_icons.py'
            script.parent.mkdir()
            shutil.copyfile(icons.__file__, script)
            env = dict(os.environ, HOME=scratch, APPDATA=scratch, USERPROFILE=scratch)
            subprocess.run([sys.executable, '-IB', script, *inputs, root], check=True, env=env)
            rgb = icons.title_icon(*inputs)
            self.assertEqual(len(rgb), 1024*1024*3)
            for size, name in icons.SIZES.items():
                self.assertEqual((root/name).read_bytes(), icons.scaled(rgb, size))


if __name__ == '__main__':
    unittest.main()
