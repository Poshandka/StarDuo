"""Offline checks for the approved public credits. Never open a site or modify a package."""
import hashlib
from pathlib import Path
import plistlib
import re
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CREDIT = 'by Poshanka'
# Display name and GitHub account intentionally have different spellings.
SITES = (
    ('github', 'GitHub', 'https://github.com/Poshandka/StarDuo'),
    ('redbook', '小红书', 'https://xhslink.com/o/3VwQf1aEJ3h'),
)
ART = {
    'github.png': '4095d689f8c52fb82812fe02e96c99730bd40a06c5b12a46c1b388ad05079d64',
    'github-small.png': '8e00577c7accc9ac16a55d97b1b95e65da5bb02de2bad1eec1905b62379e66cd',
    'redbook.png': '1f9895a5a8d34cb797c5f79e6fb53b61ed5e0efb1f381bee2dd9c412a27a9600',
    'redbook-small.png': 'b272840254b02d618db48a424142f1642fa77821241f0d765d82d56453ebdef8',
}
WINDOWS = 'packaging/windows-gui/StarDuoGui.cs'


def check_art(name, data):
    if hashlib.sha256(data).hexdigest() != ART[name]:
        raise ValueError(f'作者入口图标与核准版本不一致：{name}')


def tokens(code):
    # Preserve quoted strings (including https://), skip comments and formatting.
    return ' '.join(t for t in re.findall(r'"(?:\\.|[^"\\\r\n])*"|//[^\n]*|/\*.*?\*/|\w+|\S',
                                         code, re.S) if not t.startswith(('//', '/*')))


def check_code(name, code, *bindings):
    body = ' ' + tokens(code) + ' '
    for binding in bindings:
        if ' ' + tokens(binding) + ' ' not in body:
            raise ValueError(f'作者入口缺失或不一致：{name} · {binding}')


def check_sources(root=ROOT):
    """Check each binding, not just whether both URLs occur somewhere in the tree."""
    def check(path, *bindings):
        check_code(path, (root/path).read_text(encoding='utf-8'), *bindings)

    for name in ART:
        path = root/'packaging/builder-art'/name
        if path.is_symlink() or not path.is_file():
            raise ValueError(f'作者图标缺失：{name}')
        check_art(name, path.read_bytes())
    check('PcCoreHost/PcCoreHost.csproj',
          'Include="../packaging/builder-art/github.png;../packaging/builder-art/redbook.png"',
          'LogicalName="Author/%(Filename)%(Extension)"')
    check('Mobile/Home/ValleyMenu.cs', f'authorCredit=Art.Caption("{CREDIT}")',
          'authorPlate,authorCredit,github,redBook,cloud,help', 'OpenUrlAsync(',
          'github=new("GitHub",Sprite.GitHub)', 'redBook=new("小红书",Sprite.RedBook)',
          *(f'{key}.TouchUpInside+=async(_,_)=>await OpenWebsite("{title}","{url}")'
            for key, (_, title, url) in zip(('github', 'redBook'), SITES)))
    check('Mobile/Home/FarmArt.cs', 'sprite==Sprite.GitHub?"github.png":"redbook.png"',
          'NSBundle.MainBundle.BundlePath,"Author",file')
    check('NativeUI/LauncherHome.swift', f'Text(verbatim:"{CREDIT}")', 'ProjectLinks()',
          'case github,redbook', 'ForEach(Site.allCases)', 'openURL(site.url)',
          'UIImage(named:"Author/"+site.rawValue)',
          *(f'case .{key}:return URL(string:"{url}")' for key, _, url in SITES))
    check('packaging/mac-builder/Builder.swift', f'Text("{CREDIT}")', 'Link(destination:URL(string:url)!)',
          *(f'website("{title}",icon:"{key}",url:"{url}")' for key, title, url in SITES))
    check('packaging/mac-builder/InstallerArt.swift', f'text("{CREDIT}",')
    gui = (root/WINDOWS).read_text(encoding='utf-8')
    check_code(WINDOWS, gui, f'Put(credit,"{CREDIT}",', 'WebsiteGlyph(icon,button.GlyphSize)',
               'Process.Start(new ProcessStartInfo(address)')
    normalized = tokens(gui)
    for key, title, url in SITES:
        # The x coordinate is a layout detail, not part of the approved link.
        if not re.search(rf'AddWebsite \( {key}Link , "{title}" , "{key}" , \d+ , "{re.escape(url)}" \)',
                         normalized):
            raise ValueError(f'作者入口缺失或不一致：{WINDOWS} · {title}')


def check_binary(data, name):
    for _, title, url in SITES:
        if not any(url.encode(enc) in data for enc in ('utf-8', 'utf-16le')):
            raise ValueError(f'{name} 未包含作者链接：{title}')


def check_mac(app):
    for icon in ART:
        check_art(icon, (app/'Contents/Resources/Art'/icon).read_bytes())
    check_binary((app/'Contents/MacOS/StarDuoBuilder').read_bytes(), 'Mac')


def member(archive, path):
    if archive.namelist().count(path) != 1:
        raise ValueError(f'作者入口文件缺失或重复：{path}')
    return archive.read(path)


def check_windows(archive, root=ROOT):
    for icon in ART:
        check_art(icon, member(archive, 'tools/art/' + icon))
    packaged = member(archive, 'tools/StarDuoGui.cs').replace(b'\r\n', b'\n')
    if packaged != (root/WINDOWS).read_bytes().replace(b'\r\n', b'\n'):
        raise ValueError('Windows 助手中的作者入口源码与此版本不一致')


def check_ipa(path):
    with zipfile.ZipFile(path) as archive:
        plists = [n for n in archive.namelist() if re.fullmatch(r'Payload/[^/]+\.app/Info\.plist', n)]
        if len(plists) != 1:
            raise ValueError('无法定位作者入口对应的应用')
        prefix = plists[0].removesuffix('Info.plist')
        executable = plistlib.loads(member(archive, plists[0]))['CFBundleExecutable']
        if not executable or '/' in executable:
            raise ValueError('无效的应用可执行文件名')
        for key, _, _ in SITES:
            icon = key + '.png'
            check_art(icon, member(archive, prefix + 'Author/' + icon))
        check_binary(member(archive, prefix + executable), path.name)
