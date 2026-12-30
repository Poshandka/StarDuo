"""Build a local desktop game from the verified Steam runtime and StarDuo adapter."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import plistlib
import shutil
import stat
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream,'sha256').hexdigest()


def safe_file(path):
    mode=path.lstat()
    if not stat.S_ISREG(mode.st_mode) or getattr(mode,'st_file_attributes',0) & 0x400:
        raise ValueError('Unsupported linked file: '+path.name)
    return path


def walk(folder):
    for parent,dirs,names in os.walk(folder):
        root=Path(parent)
        if root.is_symlink() or getattr(root.lstat(),'st_file_attributes',0)&0x400:
            raise ValueError('Unexpected linked directory: '+root.name)
        dirs[:]=sorted(d for d in dirs if not d.startswith('.'))
        for d in dirs:
            path=root/d
            if path.is_symlink() or getattr(path.lstat(),'st_file_attributes',0)&0x400:
                raise ValueError('Unexpected linked directory: '+d)
        for name in sorted(names):
            if not name.startswith('.'):
                yield safe_file(root/name)


def tree_hash(entries):
    return hashlib.sha256(''.join(name+'\0'+entries[name]+'\n' for name in sorted(entries)).encode()).hexdigest()


def copy_files(files, source, dest):
    facts={}
    for file in files:
        rel=file.relative_to(source)
        target=dest/rel
        target.parent.mkdir(parents=True,exist_ok=True)
        if target.exists():raise ValueError('Duplicate desktop file: '+rel.as_posix())
        shutil.copy2(safe_file(file),target)
        facts[rel.as_posix()]=digest(target)
    return facts


def copy_content(content, dest, catalog, mac, custom_content):
    files = list(walk(content))
    if len(files) != catalog['contentFiles']:
        raise ValueError('Steam Content 文件数量不符。请检查缺失文件和多余的备份。')
    facts = copy_files(files, content.parent, dest)
    if tree_hash(facts) == catalog['contentSHA256']:
        return
    if not custom_content:
        raise ValueError('Steam Content 与原版不符。若替换过 XNB 贴图，可开启自定义素材兼容模式。')
    # Validate only the staged Content. The executable tree never gets this exception.
    tools = HERE.parent/'tools'
    checker = tools/'StarDuo.Builder' if mac else windows_builder(tools, windows_build())
    subprocess.run([checker, '--check-custom-content', dest], check=True)
    if any(digest(safe_file(content.parent/name)) != sha for name, sha in facts.items()):
        raise ValueError('Steam Content changed during packaging. Please try again.')


def copy_assets(source,dest):
    dest.mkdir(parents=True,exist_ok=True)
    for file in walk(source):
        target=dest/file.relative_to(source)
        target.parent.mkdir(parents=True,exist_ok=True)
        if target.exists():raise ValueError('Conflicting desktop component: '+target.name)
        shutil.copy2(file,target)


def package(platform,game,content,assets,stage,stock,content_catalog,*,python=None,icon=None,frameworks=None,
            custom_content=False):
    mac=platform=='mac'
    app=stage/('Stardew.app' if mac else 'Stardew')
    runtime=app/'Contents/MacOS' if mac else app
    resources=app/'Contents/Resources' if mac else app
    catalog=stock[platform]
    game_files = copy_files((game/name for name in catalog['files']), game, runtime)
    if tree_hash(game_files) != catalog['sha256']:
        raise ValueError('Steam file verification failed. Check the game version and verify its files in Steam.')
    copy_content(content, resources, content_catalog, mac, custom_content)
    copy_assets(assets,runtime)
    if frameworks is not None and frameworks.is_dir():
        copy_assets(frameworks,runtime/'FrameworkMods')
    launcher = 'StarDuo' if mac else 'StarDuo.exe'
    (runtime/launcher).rename(runtime/('Stardew' if mac else 'Stardew.exe'))
    if python:copy_assets(python,runtime/'StarDuoSupport/python')
    deps=runtime/'Stardew Valley.deps.json'
    shutil.copyfile(deps,runtime/'StardewModdingAPI.deps.json')
    shutil.copyfile(runtime/'Stardew Valley.runtimeconfig.json',runtime/'StarDuo.runtimeconfig.json')
    game_deps=json.loads(deps.read_bytes())
    own_deps=runtime/'StarDuo.deps.json'
    added=json.loads(own_deps.read_bytes())
    for name,entries in added['targets'].items():
        game_deps['targets'][name].update(entries)
    game_deps['libraries'].update(added['libraries'])
    own_deps.write_text(json.dumps(game_deps,separators=(',',':')),encoding='utf-8')
    if mac:
        shutil.copy2(safe_file(icon),resources/'App.icns')
        info={'CFBundleName':'Stardew','CFBundleDisplayName':'Stardew','CFBundleIdentifier':'org.starduo.mac.private',
              'CFBundleExecutable':'Stardew','CFBundlePackageType':'APPL','CFBundleIconFile':'App.icns',
              'CFBundleShortVersionString':(HERE.parent/'VERSION').read_text().strip(),
              'CFBundleVersion':(HERE.parent/'APP_BUILD').read_text().strip(),'LSMinimumSystemVersion':'12.0',
              'NSHighResolutionCapable':True,'NSLocalNetworkUsageDescription':'用于将 iPhone 配对为本机的游戏副屏。',
              'NSBonjourServices':['_starduo-lan._tcp']}
        (app/'Contents/Info.plist').write_bytes(plistlib.dumps(info))
        subprocess.run(['xattr','-cr',app],check=True)
        subprocess.run(['codesign','--force','--deep','--sign','-',app],check=True)
        subprocess.run(['codesign','--verify','--deep','--strict',app],check=True)
    archive=stage/'desktop.zip'
    if mac:
        # Apple's archiver preserves the code signatures of managed libraries.
        subprocess.run(['ditto','-c','-k','--sequesterRsrc','--keepParent','--noqtn',app,archive],check=True)
        with tempfile.TemporaryDirectory(dir=stage) as check:
            subprocess.run(['ditto','-x','-k',archive,check],check=True)
            subprocess.run(['codesign','--verify','--deep','--strict',Path(check)/app.name],check=True)
    else:
        with zipfile.ZipFile(archive,'x',zipfile.ZIP_DEFLATED,compresslevel=3) as out:
            for path in sorted(app.rglob('*')):
                if path.is_file():out.write(path,path.relative_to(stage))
    with zipfile.ZipFile(archive) as out:
        if out.testzip() is not None:raise ValueError('The completed game ZIP failed verification.')
    return archive


def windows_builder(tools, build):
    legacy = tools/'StarDuo.Builder.Win10.exe'
    if build < 22000 and legacy.is_file():
        return legacy
    return tools/'StarDuo.Builder.exe'


def windows_build():
    return sys.getwindowsversion().platform_version[2] if sys.platform == 'win32' else 22000


def windows_main():
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--desktop',action='store_true',required=True)
    parser.add_argument('game',type=Path)
    parser.add_argument('-o','--output',type=Path)
    parser.add_argument('--custom-content',action='store_true',help='Keep validated replacement XNB textures.')
    options=parser.add_mutually_exclusive_group()
    options.add_argument('--with-frameworks',action='store_true',help='Download the pinned optional frameworks for this and subsequent offline builds.')
    options.add_argument('--frameworks',help='Include only these frameworks: none or a comma-separated subset of cp,spacecore,gmcm.')
    args=parser.parse_args()
    game=args.game.resolve()
    if not (game/'Stardew Valley.dll').is_file():parser.error('Choose the original Windows Steam game folder.')
    version = (HERE.parent/'VERSION').read_text().strip()
    output=(args.output or HERE.parent/'output'/f'Stardew-{version}-Windows-x64.zip').resolve()
    if output.suffix.lower()!='.zip' or output.is_relative_to(game) or output.is_relative_to(HERE):
        parser.error('Choose a ZIP output outside the Steam game and desktop tools.')
    output.parent.mkdir(parents=True,exist_ok=True)
    if output.exists():parser.error('This file already exists. Use -o to choose a new ZIP.')
    layout=json.loads((HERE/'layout.json').read_text())
    for name,checksum in layout.items():
        if digest(safe_file(HERE/name))!=checksum:raise ValueError('Offline tool verification failed: '+name)
    with tempfile.TemporaryDirectory(prefix='.starduo-',dir=output.parent) as temp:
        stage=Path(temp)
        print('Checking the Steam game and building Stardew for Windows...',flush=True)
        if args.frameworks != 'none' and (args.frameworks is not None or args.with_frameworks or (HERE.parent/'framework-cache').is_dir()):
            builder = windows_builder(HERE.parent/'tools', windows_build())
            selection = ['--with-frameworks'] if args.with_frameworks else []
            if args.frameworks is not None:
                selection = ['--frameworks', args.frameworks]
            subprocess.run([builder,'--local-frameworks',stage,*selection],check=True)
        archive=package('windows',game,game/'Content',HERE/'runtime',stage,
                        json.loads((HERE/'steam.json').read_text()),json.loads((HERE/'content.json').read_text()),
                        python=HERE/'python',frameworks=stage/'FrameworkMods',custom_content=args.custom_content)
        # On Windows rename never replaces an existing destination.
        archive.rename(output)
    print(str(output))


if __name__=='__main__':
    try:windows_main()
    except (OSError,ValueError,subprocess.CalledProcessError,zipfile.BadZipFile) as error:sys.exit('Desktop build failed: '+str(error))
