"""Compile StarDuo's desktop adapters against the owner's Steam assemblies."""
import io
import json
from pathlib import Path
import shutil
import zipfile

from public_inputs import fetch_all, sha256, unzip

ROOT = Path(__file__).resolve().parents[1]


def compile_host(platform, game, work, dotnet, env, cache):
    from starduo import apply_patch, run
    windows = platform == 'windows'
    pins = ['smapi-desktop', 'python-windows', 'zeroconf-windows', 'ifaddr'] if windows else ['smapi-desktop','ui']
    downloads = fetch_all(pins, cache/'downloads')
    work.mkdir(parents=True, exist_ok=True)
    runtime = work/'runtime'
    runtime.mkdir()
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
    run([dotnet,'publish',ROOT/'desktop/Host/Host.csproj',*flags,'-r',rid,'--self-contained','false','-o',publish],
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
        frameworks=['AppKit','Network','Security','QuartzCore','GameController','ImageIO','OpenGL']
        run(['xcrun','clang++','-arch','x86_64','-mmacosx-version-min=12.0','-dynamiclib',*objects,
             *[v for fw in frameworks for v in ('-framework',fw)],'-o',mod/'libStarDuoRemote.dylib'],cwd=work,env=env)
    return runtime


def extend_windows_kit(base,output,work,dotnet,game,cache,env):
    runtime=compile_host('windows',game,work,dotnet,env,cache)
    write_windows_kit(base,output,runtime,work/'python')


def write_windows_kit(base,output,runtime,python):
    inputs={'pack.py':ROOT/'desktop/pack.py','steam.json':ROOT/'desktop/steam.json',
            'content.json':ROOT/'packaging/windows-steam.json'}
    for folder,prefix in ((runtime,'runtime'),(python,'python')):
        for file in sorted(folder.rglob('*')):
            if file.is_file():inputs[prefix+'/'+file.relative_to(folder).as_posix()]=file
    with zipfile.ZipFile(base) as original,zipfile.ZipFile(output,'x',zipfile.ZIP_DEFLATED,compresslevel=6) as kit:
        for info in original.infolist():
            if info.filename in ('starduo.cmd','README.md','LICENSES.txt'):continue
            with original.open(info) as source,kit.open(info,'w') as target:
                shutil.copyfileobj(source,target,1024*1024)
        kit.writestr('starduo.cmd',(ROOT/'starduo.cmd').read_text().replace('\n','\r\n').encode('ascii'))
        kit.write(ROOT/'docs/WINDOWS.zh-CN.md','README.md')
        kit.write(ROOT/'LICENSES.txt','LICENSES.txt')
        for name,source in inputs.items():kit.write(source,'desktop/'+name)
        kit.writestr('desktop/layout.json',json.dumps({k:sha256(p) for k,p in inputs.items()},indent=2))
    with zipfile.ZipFile(output) as kit:
        if kit.testzip() is not None:raise ValueError('The Windows desktop kit is incomplete.')
