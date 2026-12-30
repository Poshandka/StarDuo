"""Maintainer entry: assemble data-only resources for a universal offline Mac builder."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import stat
import shutil
import subprocess
import sys
import tarfile
import tempfile
import zipfile

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT))
import starduo
from make_portable_template import USER_ASSEMBLIES, FIXTURES
from scripts.desktop_build import compile_host
from scripts.public_inputs import fetch, sha256, untar_tool, verified_download
from scripts.windows_kit import verify_content_index, verify_template, template_properties
from scripts.build_identity import STAMP

ARCHES = [('arm64','arm64','node','python-macos-aarch64'),
          ('x86_64','x64','node-osx-x64','python-macos-x86_64')]


def copy(source, dest):
    dest.parent.mkdir(parents=True, exist_ok=True)
    shutil.copy(source, dest)


def pinned_host(path, digest):
    """An explicit local host always requires an independently supplied SHA-256."""
    if path is None or not re.fullmatch('[0-9a-fA-F]{64}', digest or ''):
        raise ValueError('Provide both --ios-host and --ios-host-sha256.')
    if path.is_symlink() or not path.is_file() or path.stat().st_size > 1024**3:
        raise ValueError('Expected an ordinary local device template ZIP.')
    # Keep the exact verified bytes. Do not check a path then reopen it for use.
    data = path.read_bytes()
    if hashlib.sha256(data).hexdigest() != digest.lower():
        raise ValueError('Local device template SHA-256 mismatch.')
    return data


def check_layout(archive):
    """Check the portable template boundaries before adapting its Steam catalog."""
    records = archive.infolist()
    if (sum(f.file_size for f in records) > 1024**3 or
            len({f.filename.casefold() for f in records}) != len(records) or
            archive.getinfo('starduo-template.json').file_size > 8 * 1024**2):
        raise ValueError('Unexpected device template archive size or duplicate paths.')
    meta = json.loads(archive.read('starduo-template.json'))
    prefix = meta['appPrefix']
    windows = json.loads((ROOT/'packaging/windows-steam.json').read_bytes())
    if (not re.fullmatch(r'Payload/[\w.-]+\.app/', prefix)
            or meta['supportedOriginalSHA256'] != [windows['assemblies']['Stardew Valley.dll']]):
        raise ValueError('Expected an unmodified Windows Steam template catalog.')
    expected = {row['path']: row for row in meta['files']}
    if len(expected) != len(meta['files']):
        raise ValueError('Duplicate template manifest entries.')
    modules = set()
    for module in meta['nativeModules']:
        name = module['module']
        names = [name.split('.aotdata.')[0], *module['dependencies']]
        if any(value.casefold()+'.dll' in USER_ASSEMBLIES for value in names):
            raise ValueError('A native module includes game-specific code.')
        modules.add(prefix + name)
    if not modules or modules != {n for n in expected if '.aotdata.' in n}:
        raise ValueError('Incomplete device template module inventory.')
    for info in records:
        name = info.filename
        if name == 'starduo-template.json':
            continue
        row = expected.get(name)
        if (not name.startswith(prefix) or any(p in ('', '.', '..') for p in name.split('/'))
                or '\\' in name or ':' in name or not stat.S_ISREG(info.external_attr >> 16)
                or row is None or row['bytes'] != info.file_size
                or row['externalAttributes'] & 0xffffffff != info.external_attr
                or any(tag in name for tag in FIXTURES)
                or 'sourcesymbols' in name.casefold().split('/')
                or Path(name).name.casefold() in {'compiledcore.json', 'starduofullpackage.json',
                                                'starduoresourceedition.json', 'gameruntimemanifest.json'}):
            raise ValueError('Unexpected device template member or file metadata: ' + name)


def mac_template(original, target, local_paths):
    with zipfile.ZipFile(original) as src:
        check_layout(src)
    # The shared validator checks device family, build/version, every content
    # digest, notices, local paths, and excludes private game/signing material.
    verify_template(original, local_paths)
    with zipfile.ZipFile(original) as src, zipfile.ZipFile(target,'x') as dst:
        for info in src.infolist():
            blob=src.read(info)
            if info.filename=='starduo-template.json':
                manifest=json.loads(blob)
                manifest['supportedOriginalSHA256']=[starduo.SUPPORTED_SHA256]
                blob=json.dumps(manifest,indent=2).encode()
            dst.writestr(info,blob)


def prepare_common(kit, common, game, work, dotnet, cache, env, host=None):
    if not verified_download('portable-kit-2.2.9',kit):
        raise ValueError('Expected the original, pinned 2.2.9 Windows x64 release archive.')
    if not host:
        raise ValueError('A current iOS host is required. The legacy kit supplies readers only.')
    tmp = work/'original.zip'
    with zipfile.ZipFile(kit) as source:
        # Keep using the pinned release for XNB readers, wiki scripts and notices.
        # A supplied host replaces only the iOS template.
        tmp.write_bytes(host)
        for entry in source.namelist():
            if (entry.startswith(('local/notices/','local/xnb/')) or
                    entry in ('local/build_stardew_wiki.mjs','local/stardew_wiki_guide.mjs')):
                source.extract(entry,common)
    mac_template(tmp,common/'ios-host.zip',[cache,game,work,dotnet.parent])
    with zipfile.ZipFile(tmp) as archive:
        identity = json.loads(archive.read('starduo-template.json'))['buildIdentity']
    (common/'local'/STAMP).write_text(json.dumps(identity, sort_keys=True)+'\n')
    for name in ['VERSION','APP_BUILD','desktop/steam.json','desktop/pack.py']:
        copy(ROOT/name,common/name)
    verify_content_index(ROOT/'packaging/windows-gui')
    copy(ROOT/'packaging/mac-steam.json',common/'desktop/content.json')
    for script in ('xml_reader_names.py', 'game_icons.py', 'custom_content.mjs'):
        copy(ROOT/'scripts'/script,common/'local'/script)
    runtime=compile_host('mac',game,work/'desktop',dotnet,env,cache,include_framework_archives=False)
    shutil.copytree(runtime,common/'desktop/runtime')
    blocked={'content','saves','mods','frameworkmods','modlibrary'}
    for p in common.rglob('*'):
        if (p.is_symlink() or blocked.intersection(s.lower() for s in p.relative_to(common).parts)
                or p.suffix.lower() in ('.pdb','.ipa','.xnb','.mobileprovision','.p12')
                or (p.suffix.lower()=='.zip' and p!=common/'ios-host.zip')):
            raise ValueError(f'Unexpected file in public kit: {p.name}')
    return sha256(common/'ios-host.zip')


def architecture(arch, rid, node, python, folder, work, cache, dotnet, env, digest):
    # Only the executable and notices from Node are used. No npm or global installs.
    tmp=work/('unpack-'+arch)
    untar_tool(fetch(node,cache/'downloads'),tmp)
    tool=tmp/('node-v22.16.0-darwin-'+rid)
    copy(tool/'bin/node',folder/'local/node')
    copy(tool/'LICENSE',folder/'local/Node-LICENSE.txt')
    untar_tool(fetch(python,cache/'downloads'),folder)
    tools=folder/'tools'
    subprocess.run([dotnet,'publish',ROOT/'PortableBuilder/PortableBuilder.csproj','-c','Release',
                    '-r','osx-'+rid,'--self-contained','true','-o',tools,'--nologo','-m:1',
                    '-p:UseSharedCompilation=false','-p:StarDuoPrivateBuildRoot='+str(work/('obj-'+arch)),
                    *template_properties(work/'common/ios-host.zip')],env=env,cwd=ROOT,check=True)
    for file in (tools/'StarDuo.Builder',folder/'local/node',folder/'python/bin/python3'):
        subprocess.run(['lipo',file,'-verify_arch',arch],check=True)
    if digest.encode() not in (tools/'StarDuo.Builder.dll').read_bytes() or list(tools.rglob('*.pdb')):
        raise ValueError('Mismatched builder or debug files in published tools.')
    deps=json.loads((tools/'StarDuo.Builder.deps.json').read_bytes())
    runtime=next(k.split('/')[1] for k in deps['libraries']
                 if k.startswith('runtimepack.Microsoft.NETCore.App.Runtime.osx-'+rid+'/'))
    notices=Path(env['NUGET_PACKAGES'])/('microsoft.netcore.app.runtime.osx-'+rid)/runtime
    for name in ['LICENSE.TXT','THIRD-PARTY-NOTICES.TXT']:
        copy(notices/name,folder/'local'/('dotnet-'+name))


def archive(folder, target):
    def public(info):
        if info.issym():
            if Path(info.linkname).is_absolute() or not (folder/info.name).resolve().is_relative_to(folder):
                raise ValueError('Unexpected archive link: '+info.name)
        elif not (info.isdir() or info.isfile() or info.islnk()):
            raise ValueError('Unexpected archive file: '+info.name)
        info.uid=info.gid=info.mtime=0
        info.uname=info.gname=''
        info.mode=0o755 if info.isdir() or info.mode&0o111 else 0o644
        return info
    with tarfile.open(target,'x:xz',preset=3) as bundle:
        for item in sorted(folder.iterdir()):
            bundle.add(item,arcname=item.name,filter=public)
    print(target.name, target.stat().st_size,flush=True)
    return sha256(target)


def build(args):
    game,_=starduo.find_game(args.game)
    if sha256(game/'Stardew Valley.dll')!=starduo.SUPPORTED_SHA256:
        raise ValueError('Choose the supported Mac Steam release.')
    out=args.output.resolve()
    cache=args.cache.resolve()
    if out.exists() or any(p.is_relative_to(game.parent) for p in (cache,out)):
        raise ValueError('Choose new, private build paths outside Steam.')
    host=pinned_host(args.ios_host,args.ios_host_sha256)
    cache.mkdir(mode=0o700,parents=True,exist_ok=True)
    dotnet,_,env=starduo.setup(cache,desktop=True)
    kit=args.windows_kit or fetch('portable-kit-2.2.9',cache/'downloads')
    out.parent.mkdir(exist_ok=True,parents=True)
    with tempfile.TemporaryDirectory(dir=out.parent,prefix='offline-') as tmp:
        work=Path(tmp)
        resources=work/'resources'
        resources.mkdir()
        env.update(STARDUO_BUILD_LOG=str(work/'build.log'),STARDUO_BUILD_CACHE=str(cache),TMPDIR=tmp)
        common=work/'common'
        common.mkdir()
        try:
            digest=prepare_common(kit,common,game,work,dotnet,cache,env,host)
            print('Mac iOS host SHA-256:', digest, flush=True)
        except subprocess.CalledProcessError:
            print((work/'build.log').read_text()[-2500:],file=sys.stderr)
            raise
        folders={'common':common}
        for arch,rid,node,python in ARCHES:
            folders[arch]=work/arch
            architecture(arch,rid,node,python,folders[arch],work,cache,dotnet,env,digest)
        # Share byte-identical managed assemblies. Keep native binaries architecture-specific.
        for f in sorted((folders['arm64']/'tools').rglob('*')):
            other=folders['x86_64']/f.relative_to(folders['arm64'])
            if f.is_file() and other.is_file() and sha256(f)==sha256(other):
                copy(f,common/f.relative_to(folders['arm64']))
                f.unlink()
                other.unlink()
        copy(common/'local'/STAMP, resources/STAMP)
        hashes={key:archive(folder,resources/(key+'.tar.xz')) for key,folder in folders.items()}
        (resources/'index.json').write_text(json.dumps(hashes,sort_keys=True))
        resources.rename(out)


if __name__=='__main__':
    parser=argparse.ArgumentParser(description=__doc__)
    parser.add_argument('game',type=Path)
    parser.add_argument('--cache',type=Path,required=True)
    parser.add_argument('--windows-kit',type=Path,help='Optional pinned 2.2.9 ZIP for public readers and notices only')
    parser.add_argument('--ios-host',type=Path,required=True,help='Unsigned ios-host.zip from the matching local --windows-kit build')
    parser.add_argument('--ios-host-sha256',required=True,help='Expected SHA-256 of --ios-host before Mac adaptation')
    parser.add_argument('--output',type=Path,required=True)
    build(parser.parse_args())
