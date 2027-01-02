"""Offline release checks for the four first-party link surfaces."""
from pathlib import Path
import plistlib
import sys
import tempfile
import unittest
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from scripts import author_links as links


class AuthorLinksTests(unittest.TestCase):
    def setUp(self):
        tmp = tempfile.TemporaryDirectory()
        self.addCleanup(tmp.cleanup)
        self.root = Path(tmp.name)

    def test_all_surfaces_and_swapped_or_removed_links(self):
        files = ['Mobile/Home/ValleyMenu.cs', 'Mobile/Home/FarmArt.cs', 'NativeUI/LauncherHome.swift',
                 'PcCoreHost/PcCoreHost.csproj', 'packaging/mac-builder/InstallerArt.swift',
                 'packaging/mac-builder/Builder.swift', links.WINDOWS]
        for name in files + ['packaging/builder-art/' + n for n in links.ART]:
            path = self.root/name
            path.parent.mkdir(exist_ok=True, parents=True)
            path.write_bytes((ROOT/name).read_bytes())
        links.check_sources(self.root)
        for name in (files[0], files[2], files[5], links.WINDOWS):
            path = self.root/name
            original = path.read_text()
            for old, new in ((links.CREDIT, 'uncredited'),
                             (links.SITES[0][2], links.SITES[1][2]),
                             (links.SITES[1][2], 'https://example.invalid/')):
                with self.subTest(name=name, old=old):
                    commented = '\n'.join('// ' + line for line in original.splitlines())
                    path.write_text(original.replace(old, new) + '\n' + commented)
                    with self.assertRaises(ValueError):
                        links.check_sources(self.root)
            path.write_text(original)
        path = self.root/files[2]
        path.write_text(path.read_text().replace('ProjectLinks()', '// ProjectLinks()'))
        with self.assertRaisesRegex(ValueError, 'ProjectLinks'):
            links.check_sources(self.root)
        path.write_bytes((ROOT/files[2]).read_bytes())
        art = self.root/'packaging/builder-art'
        (art/'github-small.png').write_bytes((art/'redbook.png').read_bytes())
        with self.assertRaisesRegex(ValueError, 'github-small'):
            links.check_sources(self.root)

    def test_ipa_has_both_images_and_targets(self):
        ipa = self.root/'check.ipa'
        prefix = 'Payload/Test.app/'
        for error in ('', 'missing', 'swapped', 'link'):
            with zipfile.ZipFile(ipa, 'w') as z:
                z.writestr(prefix+'Info.plist', plistlib.dumps(dict(CFBundleExecutable='Game')))
                z.writestr(prefix+'Game', b'\0'.join(s[2].encode() for s in links.SITES
                                                    if error != 'link' or s[0] != 'github'))
                for key, _, _ in links.SITES:
                    if error == 'missing' and key == 'redbook':
                        continue
                    icon = 'github' if error == 'swapped' else key
                    z.write(ROOT/'packaging/builder-art'/(icon+'.png'), prefix+'Author/'+key+'.png')
            if error:
                with self.subTest(issue=error), self.assertRaises(ValueError):
                    links.check_ipa(ipa)
            else:
                links.check_ipa(ipa)

    def test_mac_and_windows_packages(self):
        art = self.root/'Contents/Resources/Art'
        art.mkdir(parents=True)
        binary = self.root/'Contents/MacOS/StarDuoBuilder'
        binary.parent.mkdir()
        binary.write_bytes(b'\0'.join(site[2].encode() for site in links.SITES))
        for name in links.ART:
            (art/name).write_bytes((ROOT/'packaging/builder-art'/name).read_bytes())
        links.check_mac(self.root)
        binary.write_bytes(links.SITES[0][2].encode())
        with self.assertRaisesRegex(ValueError, '小红书'):
            links.check_mac(self.root)
        for bad in ('', 'art', 'source'):
            with zipfile.ZipFile(self.root/'windows.zip', 'w') as z:
                for name in links.ART:
                    if bad != 'art' or name != 'github.png':
                        z.write(art/name, 'tools/art/'+name)
                z.writestr('tools/StarDuoGui.cs', b'wrong' if bad == 'source' else (ROOT/links.WINDOWS).read_bytes())
            with zipfile.ZipFile(self.root/'windows.zip') as z:
                if bad:
                    with self.subTest(issue=bad), self.assertRaises(ValueError):
                        links.check_windows(z)
                else:
                    links.check_windows(z)
