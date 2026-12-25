"""Check the Windows diagnostic index against the authoritative Steam catalog."""
from pathlib import Path
import shutil
import tempfile
import unittest

from scripts.windows_kit import ROOT, verify_content_index

GUI = ROOT / 'packaging/windows-gui'


class WindowsContent(unittest.TestCase):
    def test_release_and_loader(self):
        verify_content_index(GUI)
        cmd = (GUI / 'Start-IPA.cmd').read_text(encoding='ascii')
        self.assertIn('SteamContent.cs', cmd)
        self.assertIn('SteamContent.txt",StarDuo.SteamContent', cmd)

    def test_reject_bad_diff_indexes(self):
        with tempfile.TemporaryDirectory() as work:
            folder = Path(work) / 'windows-gui'
            folder.mkdir()
            shutil.copyfile(GUI.parent / 'windows-steam.json', folder.parent / 'windows-steam.json')
            src = (GUI / 'SteamContent.txt').read_text(encoding='utf-8')
            first, tail = src.split('\n', 1)
            for label, data in [('missing', tail), ('duplicate', first+'\n'+src),
                                ('modified', '0'*64+src[64:]), ('size', first[:65]+'-2 new\n'+tail),
                                ('path', first.lower()+'\n'+tail)]:
                with self.subTest(label=label):
                    (folder / 'SteamContent.txt').write_text(data, encoding='utf-8')
                    with self.assertRaises(ValueError):
                        verify_content_index(folder)
