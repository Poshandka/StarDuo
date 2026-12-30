"""Build the redistributable Windows x64 tools and their matching device template."""

import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import struct
import subprocess
import sys
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
from make_portable_template import USER_ASSEMBLIES, player_generated
from package_full_ipa import checked_member, digest, local_prefixes
from starduo import deliver
from scripts.build_identity import STAMP, release, validate_identity, validate_info
from scripts.public_inputs import FRAMEWORK_NOTICES


def verify_content_index(gui):
    """The GUI's diagnostic list must describe the same tree as both packagers."""
    hashes = {}
    for line in (gui/'SteamContent.txt').read_text(encoding='utf-8').splitlines():
        checksum, size, name = line.split(' ', 2)
        if (not size.isdecimal() or len(checksum) != 64 or name in hashes
                or '\\' in name or any(not p or p.startswith('.') for p in name.split('/'))):
            raise ValueError('Invalid Windows Steam Content index.')
        hashes[name] = checksum
    digest = hashlib.sha256()
    for name in sorted(hashes):
        digest.update(('Content/' + name + '\0' + hashes[name] + '\n').encode())
    for platform in ('windows', 'mac'):
        catalog = json.loads((gui.parent/(platform+'-steam.json')).read_text())
        if (len(hashes) != catalog['contentFiles'] or digest.hexdigest() != catalog['contentSHA256']
                or len({name.lower() for name in hashes}) != len(hashes)):
            raise ValueError('Content index does not match the '+platform+' Steam catalog.')


def verify_template(template, paths):
    prefixes = local_prefixes([Path.home(), ROOT, template, *paths])
    with zipfile.ZipFile(template) as archive:
        meta = json.loads(archive.read('starduo-template.json'))
        prefix = meta['appPrefix']
        info = plistlib.loads(archive.read(prefix + 'Info.plist'))
        current = release()
        validate_info(info, current)
        identity = meta.get('buildIdentity')
        validate_identity(identity, 'template', current)
        if json.loads(archive.read(prefix + STAMP)) != identity:
            raise ValueError('The template metadata does not match the app.')
        catalog = json.loads((ROOT/'packaging/windows-steam.json').read_text())
        if (meta.get('format') != 'starduo-portable-host-v2' or meta['brandingIncluded']
                or catalog['assemblies']['Stardew Valley.dll'] not in meta['supportedOriginalSHA256']
                or any(meta[k] for k in ('gameAotIncluded', 'originalGameAssembliesIncluded', 'gameContentIncluded'))):
            raise ValueError('The template must support the verified Windows Steam game.')
        blocked = {'content', 'saves', 'mods', 'modlibrary', 'cosmeticmods', 'frameworkmods', 'optionalmodsupport', 'xcuserdata', '_codesignature'}
        expected = {entry['path']: entry for entry in meta['files']}
        if any(prefix+'ThirdPartyNotices/'+name not in expected for name in FRAMEWORK_NOTICES):
            raise ValueError('The iOS template is missing framework notices.')
        names = archive.namelist()
        if len(names) != len(set(names)) or set(names) != set(expected) | {'starduo-template.json'}:
            raise ValueError('Incomplete template manifest.')
        for name, entry in expected.items():
            path = Path(name.lower())
            if (player_generated(name) or path.name in USER_ASSEMBLIES or blocked.intersection(path.parts) or path.suffix in {
                    '.ipa', '.mobileprovision', '.p12', '.pfx', '.pdb', '.xnb', '.zip'}):
                raise ValueError('Unexpected file in the template: ' + name)
            with archive.open(name) as stream:
                if checked_member(stream, prefixes, name) != entry['sha256']:
                    raise ValueError('Template checksum failed: ' + name)

        return identity


def template_properties(template):
    # Pin the exact binary plist whose effective iPad declarations we validated.
    # The portable host never rewrites it, including during Mac catalog conversion.
    with zipfile.ZipFile(template) as z:
        meta = json.loads(z.read('starduo-template.json'))
        validate_identity(meta.get('buildIdentity'), 'template')
        data = z.read(meta['appPrefix']+'Info.plist')
        validate_info(plistlib.loads(data), meta['buildIdentity'])
        return ['-p:StarDuoHostSHA256=' + digest(template),
                '-p:StarDuoPlistSHA256=' + hashlib.sha256(data).hexdigest(),
                '-p:StarDuoSourceId=' + meta['buildIdentity']['sourceId']]


def require_x64(path):
    with path.open('rb') as stream:
        if stream.read(2) != b'MZ':
            raise ValueError('Missing Windows executable: ' + path.name)
        stream.seek(0x3c)
        stream.seek(struct.unpack('<I', stream.read(4))[0])
        if stream.read(6) != b'PE\0\0\x64\x86':
            raise ValueError('Expected a Windows x64 executable: ' + path.name)


def build_kit(template, output, work, dotnet, local_paths=(), *, windows10_compat=False):
    work.mkdir(parents=True, exist_ok=True)
    gui = ROOT/'packaging/windows-gui'
    verify_content_index(gui)
    identity = verify_template(template, [work, dotnet.parent, *local_paths])
    pins = template_properties(template)
    # Both apphosts reference the same StarDuo.Builder.dll. Keep CET on Windows 11.
    # The legacy switch only affects the default launcher in older command-line flows.
    def publish(folder, compat):
        target = work/folder
        subprocess.run([dotnet, 'publish', ROOT/'PortableBuilder/PortableBuilder.csproj', '-c', 'Release',
                        '-r', 'win-x64', '--self-contained', 'true', '--nologo', '-o', target,
                        *(['-p:StarDuoWindows10Builder=true'] if compat else []),
                        '-p:StarDuoPrivateBuildRoot=' + str(work/(folder+'-build')),
                        *pins], cwd=ROOT, check=True)
        require_x64(target/'StarDuo.Builder.exe')
        return target
    tools = publish('tools', windows10_compat)
    compatible = tools if windows10_compat else publish('compatible', True)
    if digest(tools/'StarDuo.Builder.dll') != digest(compatible/'StarDuo.Builder.dll'):
        raise ValueError('Windows launchers do not have matching managed code.')
    require_x64(tools/'coreclr.dll')
    deps = json.loads((tools/'StarDuo.Builder.deps.json').read_text())
    runtime = next(k.split('/')[1] for k in deps['libraries'] if k.startswith('runtimepack.Microsoft.NETCore.App.Runtime.win-x64/'))
    packages = Path(os.environ.get('NUGET_PACKAGES', Path.home()/'.nuget/packages'))
    notices = packages/'microsoft.netcore.app.runtime.win-x64'/runtime
    stage = work/'windows-x64.zip'
    with zipfile.ZipFile(stage, 'x', zipfile.ZIP_DEFLATED, compresslevel=6) as archive:
        archive.write(template, 'ios-host.zip', zipfile.ZIP_STORED)
        archive.writestr('starduo.cmd', (ROOT/'starduo.cmd').read_text().replace('\n', '\r\n').encode('ascii'))
        archive.writestr('Start-IPA.cmd', (gui/'Start-IPA.cmd').read_text().replace('\n', '\r\n').encode('ascii'))
        archive.write(gui/'StarDuoGui.cs', 'tools/StarDuoGui.cs')
        archive.write(gui/'PcMods.cs', 'tools/PcMods.cs')
        for helper in ('pc_mods.py', 'pc_saves.py'):
            archive.write(ROOT/'scripts'/helper, 'tools/'+helper)
        archive.write(gui/'SteamContent.cs', 'tools/SteamContent.cs')
        archive.write(gui/'SteamContent.txt', 'tools/SteamContent.txt')
        archive.write(gui/'KitRepair.cs', 'tools/KitRepair.cs')
        archive.write(gui/'BuilderUpdate.cs', 'tools/BuilderUpdate.cs')
        archive.write(compatible/'StarDuo.Builder.exe', 'tools/StarDuo.Builder.Win10.exe')
        for image in sorted((ROOT/'packaging/builder-art').iterdir()):
            if image.suffix in {'.png', '.ico'}:
                archive.write(image, 'tools/art/' + image.name)
        archive.write(ROOT/'docs/WINDOWS.zh-CN.md', 'README.md')
        archive.write(ROOT/'VERSION', 'VERSION')
        # Keep within the existing updater's allowlist (local/, tools/, desktop/).
        archive.writestr('local/' + STAMP, json.dumps(identity, sort_keys=True)+'\n')
        for name in ['LICENSE', 'LICENSES.txt', 'Vendor/lz4/LICENSE', 'TextCopy.Ios/Upstream/LICENSE']:
            archive.write(ROOT/name, name)
        for file in sorted((ROOT/'licenses').glob('*.txt')):
            archive.write(file, 'licenses/' + file.name)
        for name in ['LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT']:
            archive.write(notices/name, 'licenses/dotnet-' + name)
        for file in sorted(tools.rglob('*')):
            if file.is_file():
                if file.suffix.lower() in ('.pdb', '.user'):
                    raise ValueError('Unexpected debug or personal file: ' + file.name)
                archive.write(file, 'tools/' + file.relative_to(tools).as_posix())
    with zipfile.ZipFile(stage) as archive:
        if archive.testzip() is not None:
            raise ValueError('The Windows kit failed ZIP verification.')
    deliver(stage, output)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--windows10-compat', action='store_true')
    for name in ('app', 'dotnet', 'work-dir', 'output'):
        parser.add_argument('--' + name, type=Path, required=True)
    args = parser.parse_args()
    work = args.work_dir.resolve()
    work.mkdir(parents=True, exist_ok=False)
    template = work/'ios-host.zip'
    subprocess.run([sys.executable, ROOT/'make_portable_template.py', '--app', args.app,
                    '--work-dir', work/'template-stage', '--output', template], check=True)
    build_kit(template, args.output.resolve(), work, args.dotnet.resolve(), [args.app.resolve()],
              windows10_compat=args.windows10_compat)


if __name__ == '__main__':
    main()
