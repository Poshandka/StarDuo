"""The resource-free iOS target uses the main project's game and graphics transforms."""
import hashlib
import json
import mmap
import os
import plistlib
from pathlib import Path
import re
import subprocess
import sys

from make_portable_template import USER_ASSEMBLIES, validate_portable_tiles
from package_full_ipa import digest
from .prepare import prepare

ROOT = Path(__file__).resolve().parent
MADEIRA = '6d79c0113d247582daff8f3a59ddba6c0a0f93d9'
SOURCE = 'https://github.com/willfaust/Madeira.git'
BUNDLE = 'org.nxnative.labs.steam413150'  # Keep the existing independent app's data container.


def stage_steam(work):
    # Build exactly the pinned files, never a potentially modified checkout.
    source = os.environ.get('STARDUO_MADEIRA_SOURCE')
    if not source:
        source = work/'Madeira.git'
        subprocess.run(['git', 'init', '-q', '--bare', source], check=True)
        subprocess.run(['git', '-C', source, 'fetch', '--no-tags', '--depth=1', SOURCE, MADEIRA], check=True)
    result = work/'Madeira'
    result.mkdir()
    subset = ['app/Madeira/SwiftSteam', 'app/Madeira/SteamCloud.swift',
              'app/Madeira/SteamInstall.swift', 'app/Madeira/SteamKeyValues.swift',
              'LICENSE', 'LICENSE-BCD.md', 'LICENSE-EXCEPTION.md', 'THIRD-PARTY-NOTICES.md', 'LICENSES']
    archive = subprocess.check_output(['git', '-C', source, 'archive', MADEIRA, *subset])
    subprocess.run(['tar', '-x', '-C', result], check=True, input=archive)
    return result


def stage(work, content, framework, prepared, tool, dotnet, run):
    root = work/'Mobile'
    prepare(content, root)
    report = json.loads((work/'Logs/prepare-rendering-framework.log').read_text())
    if (report['Prepared'] != 31 or Path(report['Source']).resolve() != framework.resolve()
            or Path(report['Target']).resolve() != prepared.resolve()):
        raise ValueError('Wrong rendering framework or missing hooks')
    run('mobile-api', [dotnet, tool, 'audit', work/'PreparedGame/Stardew Valley.dll', prepared])
    audit = json.loads((work/'Logs/mobile-api.log').read_text())
    if audit['Missing'] or audit['Checked'] < 400:
        raise ValueError('Game and graphics APIs differ')
    return stage_steam(root)


def arguments(work, framework, sdk, source, run):
    run('mobile-steam-' + sdk, ['/bin/bash', ROOT/'native.sh', sdk, source, work/'Mobile'])
    return ['-m:1', '-p:PortablePcHost=true', '-p:StarDuoOnDevice=true',
            '-p:MobileVerificationFramework=' + str(framework), '-p:ApplicationId=' + BUNDLE,
            '-p:ApplicationTitle=Stardew', '-p:TrimMode=partial', '-p:MtouchLink=SdkOnly',
            '-p:DynamicRegistrationSupported=false', '-p:MtouchExtraArgs=--optimize=remove-dynamic-registrar',
            '-p:UseSharedCompilation=false'] + (['-p:Registrar=managed-static'] if sdk=='iphonesimulator' else [])


def embedded_sgen_profiles(executable):
    """Linked settings only. The order of strings in a binary isn't startup order."""
    pattern = rb'\x00nursery-size=([0-9]+[kKmMgG]?),major=(marksweep(?:-conc(?:-par)?)?)(?=[,\x00])'
    if not executable.stat().st_size:
        return []
    with executable.open('rb') as src, mmap.mmap(src.fileno(), 0, access=mmap.ACCESS_READ) as data:
        pairs = sorted(set(re.findall(pattern, data)))
    return [dict(nursery=n.decode('ascii'), major=m.decode('ascii')) for n, m in pairs]


def sgen_major(profiles):
    values = {p['major'] for p in profiles}
    return values.pop() if len(values) == 1 else None


def embedded_sgen_major(executable):
    return sgen_major(embedded_sgen_profiles(executable))


def strip_build_inputs(app, work, framework, prepared):
    # Only remove compile-only references inside a newly built output.
    if not app.resolve().is_relative_to((work/'Builds').resolve()) or app.name != 'PcCoreHost.app':
        raise ValueError('Expected the private build output')
    for path in app.iterdir():
        if path.name.casefold() in USER_ASSEMBLIES:
            if path.is_symlink() or not path.is_file():
                raise ValueError('Unexpected compile input')
            path.unlink()
    def hooks(image):
        return set(re.findall(rb'__StarDuo_Original_[0-9A-Fa-f]{8}\x00', image))
    expected = hooks(prepared.read_bytes())
    image = (app/'MonoGame.Framework.dll').read_bytes()
    if (len(expected) != 31 or hooks(image) != expected or b'OriginalBodyAttribute' not in image or
            b'HostedTextureSlices' not in image or digest(app/'ios-framework.bin') != digest(framework)):
        raise ValueError('Unverified mobile graphics ABI')
    if not all(x in (app/'SkiaSharp.dll').read_bytes() for x in (b'SKPMColor\0', b'SKBitmap\0', b'SKImageInfo\0')):
        raise ValueError('Incomplete SkiaSharp')
    validate(app)


def validate(app):
    info = plistlib.loads((app/'Info.plist').read_bytes())
    if (info['CFBundleIdentifier'] != BUNDLE or sorted(info['UIDeviceFamily']) != [1, 2]
            or BUNDLE+'.transfer.game' not in info.get('BGTaskSchedulerPermittedIdentifiers', [])
            or 'processing' not in info.get('UIBackgroundModes', []) or not info.get('UIFileSharingEnabled')):
        raise ValueError('Wrong mobile identity or missing file and background capabilities')
    banned = USER_ASSEMBLIES | {'content','starduo.gamexmlserializers.dll','compiledcore.json',
                                'sourcesymbols','starduofullpackage.json','savegameinfo'}
    for path in app.rglob('*'):
        if path.name.casefold() in banned or path.suffix.lower() in {'.xnb','.xwb','.xsb','.xgs'}:
            raise ValueError('Private game file in the on-device app: '+path.name)
    required = {'Local.dll','PcCoreHost.dll','ios-framework.bin','StarDuo.png',
                'StarDuo.ModRuntime.dll','MonoGame.Framework.dll','dm/launcher.json','GameRuntime/StardewModdingAPI.dll'}
    if not all((app/name).is_file() for name in required):
        raise ValueError('Incomplete mobile host')
    for icon in ('github.png', 'redbook.png'):
        path = app/'Author'/icon
        if (not path.is_file() or path.is_symlink()
                or path.read_bytes() != (ROOT.parent/'packaging/builder-art'/icon).read_bytes()):
            raise ValueError('Missing or mismatched author icon: ' + icon)
    validate_portable_tiles(app)
    loader = (app/'GameRuntime/StardewModdingAPI.dll').read_bytes()
    if not all(x in loader for x in (b'ReadSlice', b'PlainOperand')):
        raise ValueError('Missing SMAPI hooks')
    manifest = json.loads((app/'GameRuntimeManifest.json').read_bytes())['files']
    runtime = app/'GameRuntime'
    if {e['path'] for e in manifest} != {p.relative_to(runtime).as_posix() for p in runtime.rglob('*') if p.is_file()}:
        raise ValueError('Unexpected files in the mobile runtime')
    for e in manifest:
        path = runtime/e['path']
        if ((e['path']!='StardewModdingAPI.dll' and not e['path'].startswith('smapi-internal/'))
                or e['bytes']!=path.stat().st_size or e['sha256']!=digest(path)):
            raise ValueError('Unexpected SMAPI file')
    modules = set()
    for file in app.glob('*.aotdata.*'):
        names = re.findall(rb'([A-Za-z0-9_. -]+)\x00([0-9A-F-]{36})\x00',file.read_bytes())
        if any(n.decode().casefold()+'.dll' in USER_ASSEMBLIES or n==b'PcCoreHost' for n,_ in names):
            raise ValueError('AOT depends on private game assemblies')
        modules.add(file.name.split('.aotdata.')[0])
    if info.get('DTPlatformName')=='iphoneos' and not {'StarDuo.ModLibrary','ModManagement','Local',
            'StarDuo.ModRuntime','MonoGame.Framework','System.Collections','System.Linq'} <= modules:
        raise ValueError('Incomplete BCL AOT profile')
