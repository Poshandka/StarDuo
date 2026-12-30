"""Compile StarDuo's desktop adapters against the owner's Steam assemblies."""
import hashlib
import io
import json
from pathlib import Path
import shutil
import zipfile

from public_inputs import MAC_INPUTS, fetch_all, sha256, stage_framework_mods, unzip

ROOT = Path(__file__).resolve().parents[1]


def compile_host(platform, game, work, dotnet, env, cache, *, windows10_compat=False, include_framework_archives=True,
                 frameworks=None):
    from starduo import apply_patch, run
    windows = platform == 'windows'
    pins = ['smapi-desktop', 'python-windows', 'zeroconf-windows', 'ifaddr'] if windows else MAC_INPUTS
    downloads = fetch_all(pins, cache/'downloads')
    work.mkdir(parents=True, exist_ok=True)
    runtime = work/'runtime'
    runtime.mkdir()
    stage_framework_mods(runtime, cache/'downloads', include_archives=include_framework_archives, frameworks=frameworks)
    os_name = 'windows' if windows else 'macOS'
    with zipfile.ZipFile(downloads['smapi-desktop']) as installer:
        packed = installer.read(f'SMAPI 4.5.2 installer/internal/{os_name}/install.dat')
    with zipfile.ZipFile(io.BytesIO(packed)) as smapi:
        for entry in smapi.infolist():
            if entry.is_dir() or not (entry.filename=='StardewModdingAPI.dll' or entry.filename.startswith('smapi-internal/')):
                continue
            if '..' in Path(entry.filename).parts or entry.filename.startswith('/') or '\\' in entry.filename:
                raise ValueError('Unexpected SMAPI path')
            smapi.extract(entry,runtime)
    rid = 'win-x64' if windows else 'osx-x64'
    flags = ['-c','Release','--nologo','-p:StarDuoPrivateBuildRoot='+str(work/'build')]
    publish = work/'host'
    run([dotnet,'publish',ROOT/'desktop/Host/Host.csproj',*flags,'-r',rid,'--self-contained','false','-o',publish,
         *(['-p:CETCompat=false'] if windows and windows10_compat else [])],
        cwd=ROOT,env=env)
    for name in ('StarDuo'+('.exe' if windows else ''),'StarDuo.dll','StarDuo.ModLibrary.dll','StarDuo.deps.json'):
        shutil.copy2(publish/name,runtime/name)
    mod = runtime/'StarDuoCompanion'
    run([dotnet,'build',ROOT/'desktop/Companion/Companion.csproj',*flags,
         '-p:GameReferences='+str(game),'-p:SmapiRoot='+str(runtime),'-p:DesktopPlatform='+platform,
         '-o',work/'companion'],cwd=ROOT,env=env)
    mod.mkdir()
    for name in ('StarDuo.Companion.dll','StarDuo.ModLibrary.dll'):
        shutil.copy2(work/'companion'/name,mod/name)
    shutil.copy2(ROOT/'desktop/Companion/manifest.json',mod/'manifest.json')
    for item in ('LICENSE','LICENSES.txt','licenses/SMAPI.txt'):
        path=ROOT/item
        if path.is_file():
            licenses=runtime/'StarDuoSupport/licenses'
            licenses.mkdir(parents=True,exist_ok=True)
            shutil.copy2(path,licenses/path.name)
    if windows:
        for name in ('python-windows','zeroconf-windows','ifaddr'):
            unzip(downloads[name],work/'python',prefix=False)
        shutil.copy2(ROOT/'desktop/Windows/remote.py', runtime/'StarDuoSupport/remote.py')
    else:
        ui=work/'ui'
        unzip(downloads['ui'],ui,keep=(ROOT/'packaging/ui-files.txt').read_text().splitlines())
        apply_patch(ui,'shared-ui.patch',env)
        flags=['-arch','x86_64','-mmacosx-version-min=12.0','-fobjc-arc','-fblocks','-O2','-I',ui/'dm/host']
        objects=[]
        sources=[ROOT/'desktop/Mac/Bridge.m',ROOT/'desktop/Mac/PairingPanel.m']
        sources += [ROOT/'NativeUI'/x for x in ('ModPreview.m','RemoteSession.mm','LanTransport.m','PairingStore.m','FrameReadback.m')]
        for source in sources:
            obj=work/(source.stem+'.o')
            run(['xcrun','clang',*flags,*(['-std=c++17'] if source.suffix=='.mm' else []),
                 '-c',source,'-o',obj],cwd=work,env=env)
            objects.append(obj)
        system_frameworks=['AppKit','Network','Security','QuartzCore','GameController','ImageIO','OpenGL']
        run(['xcrun','clang++','-arch','x86_64','-mmacosx-version-min=12.0','-dynamiclib','-install_name','@rpath/libStarDuoRemote.dylib',*objects,
             *[v for fw in system_frameworks for v in ('-framework',fw)],'-o',mod/'libStarDuoRemote.dylib'],cwd=work,env=env)
    return runtime


def extend_windows_kit(base,output,work,dotnet,game,cache,env,*,windows10_compat=False):
    runtime=compile_host('windows',game,work,dotnet,env,cache,windows10_compat=windows10_compat,
                         include_framework_archives=False)
    # Only public readers, tools and notices are copied to the distributable kit.
    local = work/'local'
    downloads = fetch_all(['node-win-x64', 'xnb', 'harmony', 'nvorbis'], cache/'downloads')
    unzip(downloads['node-win-x64'], local, keep=['node.exe', 'LICENSE'])
    (local/'LICENSE').rename(local/'Node-LICENSE.txt')
    for name in ('build_stardew_wiki.mjs', 'stardew_wiki_guide.mjs'):
        shutil.copyfile(work.parent/'dependencies/ui/scripts'/name, local/name)
    modules = ['core/xnb-core.module.js', 'readers/xnb-readers.module.js', 'plugins/stardewvalley/index.module.js']
    unzip(downloads['xnb'], local/'xnb', keep=['dist/'+name for name in modules] + ['LICENSE'])
    (local/'xnb/package.json').write_text('{"type":"module"}\n')
    for name in ['game_icons.py', 'xml_reader_names.py', 'custom_content.mjs']:
        shutil.copyfile(ROOT/'scripts'/name, local/name)
    for name in ['LICENSE.txt', 'ThirdPartyNotices.txt']:
        source = dotnet.parent/name
        if source.is_file():
            shutil.copy2(source, local/('dotnet-sdk-'+name))
    notices = local/'notices'
    for component in ('harmony', 'nvorbis'):
        unzip(downloads[component], notices/component, prefix=component != 'harmony', keep=['LICENSE'])
    builds = [work.parent/'dependencies/SMAPI-source-4.5.2/src/SMAPI/obj/project.assets.json',
              work.parent/'game-build/Builds/ios-arm64/obj/PcCoreHost/project.assets.json']
    packages = Path(env['NUGET_PACKAGES'])
    bundled = {'skiasharp', 'skiasharp.nativeassets.ios', 'newtonsoft.json', 'newtonsoft.json.bson', 'pintail'}
    versions = {name.lower() for build in builds for name in json.loads(build.read_text())['libraries']}
    for package in sorted(versions):
        if package.split('/')[0] not in bundled:
            continue
        for file in sorted((packages/package).glob('*')):
            if file.is_file() and ('license' in file.name.lower() or 'notice' in file.name.lower()):
                target = notices/package
                target.mkdir(parents=True, exist_ok=True)
                shutil.copyfile(file, target/file.name)
    write_windows_kit(base,output,runtime,work/'python',local)


def write_windows_kit(base,output,runtime,python,local):
    inputs={'pack.py':ROOT/'desktop/pack.py','steam.json':ROOT/'desktop/steam.json',
            'content.json':ROOT/'packaging/windows-steam.json'}
    for folder,prefix in ((runtime,'runtime'),(python,'python')):
        for file in sorted(folder.rglob('*')):
            if file.is_file():
                relative = file.relative_to(folder)
                if prefix == 'runtime' and (file.suffix.lower() == '.zip' or 'frameworkmods' in (p.lower() for p in relative.parts)):
                    raise ValueError('A public desktop runtime cannot include Mod archives: '+relative.as_posix())
                inputs[prefix+'/'+relative.as_posix()]=file
    with zipfile.ZipFile(base) as original,zipfile.ZipFile(output,'x',zipfile.ZIP_DEFLATED,compresslevel=6) as kit:
        for info in original.infolist():
            if info.filename in ('starduo.cmd','README.md','LICENSES.txt'):continue
            with original.open(info) as source,kit.open(info,'w') as target:
                shutil.copyfileobj(source,target,1024*1024)
        kit.writestr('starduo.cmd',(ROOT/'starduo.cmd').read_text().replace('\n','\r\n').encode('ascii'))
        kit.write(ROOT/'docs/WINDOWS.zh-CN.md','README.md')
        kit.write(ROOT/'LICENSES.txt','LICENSES.txt')
        for file in sorted(local.rglob('*')):
            if file.is_file():
                kit.write(file, 'local/'+file.relative_to(local).as_posix())
        for name,source in inputs.items():kit.write(source,'desktop/'+name)
        kit.writestr('desktop/layout.json',json.dumps({k:sha256(p) for k,p in inputs.items()},indent=2))
        # A GUI can recover only pinned kit components from the original ZIP,
        # even when the portable .NET or Python executables are missing.
        checks = []
        for name in sorted(kit.namelist()):
            if name in ('VERSION', 'ios-host.zip') or name.startswith(('tools/', 'desktop/', 'local/')):
                with kit.open(name) as entry:
                    checksum = hashlib.file_digest(entry, 'sha256').hexdigest()
                checks.append(f'{checksum} {kit.getinfo(name).file_size} {name}\n')
        kit.writestr('tools/kit-files.sha256',''.join(checks))

    with zipfile.ZipFile(output) as kit:
        if kit.testzip() is not None:raise ValueError('The Windows desktop kit is incomplete.')
