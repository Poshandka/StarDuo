"""Mac GUI adapter for the precompiled, native offline kit. Only --prepare may fetch Mods."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import shutil
import signal
import subprocess
import sys
import tempfile
import zipfile

HERE = Path(__file__).resolve().parent
LABELS = {'cp': 'Content Patcher', 'spacecore': 'SpaceCore', 'gmcm': 'GMCM'}
RECIPE = ('scripts/public_inputs.py', 'Vendor/lz4/source.json', 'packaging/dependencies.json',
          'build_full_ipa.py', 'package_full_ipa.py', 'scripts/local_toolchain.py', 'VERSION', 'APP_BUILD')


def check_kit(kit, source, target):
    # Swift has verified the archive before extraction. Confirm this mode has
    # its own tools and the kit still matches the embedded source release.
    for key in ('VERSION', 'APP_BUILD'):
        if (kit/key).read_bytes().strip() != (source/key).read_bytes().strip():
            raise ValueError('离线组件版本不匹配，请重新解压助手。')
    if target == 'ipa':
        tools = ('tools/StarDuo.Builder', 'local/node', '/usr/bin/sips')
        files = ('ios-host.zip', 'local/build_stardew_wiki.mjs', 'local/stardew_wiki_guide.mjs',
                 'local/xml_reader_names.py', 'local/xnb/dist/core/xnb-core.module.js')
    else:
        tools = ('/usr/bin/xattr', '/usr/bin/codesign', '/usr/bin/ditto')
        files = ('desktop/pack.py', 'desktop/steam.json', 'desktop/content.json',
                 'desktop/runtime/StarDuo', 'desktop/runtime/StarDuoCompanion/libStarDuoRemote.dylib')
    for name in (*tools, *files):
        path = kit/name
        if (not path.is_file() or not path.stat().st_size
                or (name in tools and not os.access(path, os.X_OK))):
            raise ValueError('缺少必要的离线组件或系统工具：' + name)


def inspect(args, work, kit, inputs, keys):
    items = []
    try:
        check_kit(kit, work/'source', args.target)
        items.append(dict(id='offline', label='打包组件', state='ready',
                          detail='iPhone 和 iPad 组件' if args.target == 'ipa' else 'Mac 桌面组件'))
    except (OSError, ValueError) as error:
        items.append(dict(id='offline', label='打包组件', state='manual', detail=str(error)))
        return items
    cache = args.cache
    downloads = cache/'downloads'
    parent = next(p for p in (cache, *cache.parents) if p.exists())
    if (not parent.is_dir() or not os.access(parent, os.W_OK | os.X_OK) or downloads.is_symlink()
            or (downloads.exists() and not downloads.is_dir())):
        items.append(dict(id='cache', label='构建缓存', state='manual', detail='请选择独立的可写缓存文件夹。'))
        return items

    for key in keys:
        mod = inputs.FRAMEWORK_IDS[key]
        name = inputs.FRAMEWORK_PINS[mod]
        path = downloads/inputs.PINS[name][1]
        try:
            if args.action == 'prepare' and not inputs.verified_download(name, path):
                # Downloads are staged under the run directory so cancellation
                # cannot leave temporary archives in the shared download cache.
                print('正在准备 ' + LABELS[key] + '…', flush=True)
                verified = inputs.fetch(name, work/'downloads')
                downloads.mkdir(exist_ok=True)
                verified.replace(path)
            ok = inputs.verified_download(name, path)
            if ok and args.action == 'build':
                copy = work/'frameworks'/(mod + '.zip')
                shutil.copyfile(path, copy)
                ok = inputs.verified_download(name, copy)
            state = 'ready' if ok else 'invalid' if path.exists() else 'missing'
            detail = '已校验，可离线使用' if ok else '请联网点「一键补齐」或取消勾选'
        except (OSError, ValueError, subprocess.CalledProcessError) as exc:
            state, detail = 'invalid', '请检查网络、磁盘与缓存权限后重试'
            print(str(exc), file=sys.stderr, flush=True)
        items.append(dict(id=key, label=LABELS[key], state=state, detail=detail))
    return items


def pc_root(contents):
    primary = contents/'MacOS/Mods'
    if primary.exists() or primary.is_symlink():
        return primary
    for other in (contents/'Mods', contents.parent/'Mods'):
        if other.exists() or other.is_symlink():
            return other
    return primary


def worker(args, work):
    # Use the same game catalog and hash validation as the source build.
    source = work/'source'
    with zipfile.ZipFile(HERE/'Source.zip') as archive:
        for member in RECIPE:
            archive.extract(member, source)
    sys.path.insert(0, str(source))
    from scripts import public_inputs as inputs
    from build_full_ipa import find_game, SUPPORTED_SHA256

    keys = inputs.parse_frameworks(args.frameworks)
    kit = Path(os.environ.get('STARDUO_OFFLINE_KIT', ''))
    if not kit.is_absolute() or not kit.is_dir():
        raise ValueError('找不到离线工具包，请重新打开打包助手。')
    kit = kit.resolve()
    (work/'frameworks').mkdir()
    items = inspect(args, work, kit, inputs, keys)
    missing = [item for item in items if item['state'] != 'ready']
    if args.action != 'build':
        print(json.dumps(dict(ready=not missing, items=items), ensure_ascii=False), flush=True)
        return
    if missing:
        raise ValueError(missing[0]['label'] + ' · ' + missing[0]['detail'])
    game, content = find_game(args.game)
    if any(path.is_symlink() for path in (game, game.parent/'Resources', game.parent/'Resources/Content')):
        raise ValueError('请使用本机实际的 Steam 游戏目录和 Content，不能是链接。')
    if inputs.sha256(game/'Stardew Valley.dll') != SUPPORTED_SHA256:
        raise ValueError('请使用受支持的原版 Steam 游戏。')
    save_dir = None
    if args.saves:
        sys.path.insert(0, str(HERE))
        import pc_saves
        print('正在核对所选存档…', flush=True)
        save_root, save_plan = args.saves
        farms = json.loads(save_plan.read_bytes())
        save_dir = work/'selected-farms'
        pc_saves.stage(save_root, farms, save_dir)
    local = getattr(args, 'pc_mods', None)
    if local:
        sys.path.insert(0, str(HERE))
        import pc_mods
        print('正在检查电脑上的 Mod 和前置…', flush=True)
        selected = json.loads(local.read_bytes())
        pc_mods.stage(pc_root(game.parent), args.target, args.frameworks,
                      selected, work/'pc-selected' if args.target == 'ipa' else work/'frameworks')
    if args.target == 'ipa':
        print('正在准备完整 IPA…', flush=True)
        # All helpers operate inside this run, including the serializer compiler.
        os.environ.update(STARDUO_OFFLINE_PYTHON=sys.executable,
                          STARDUO_OFFLINE_FRAMEWORKS=str(work/'frameworks'))
        subprocess.run([kit/'tools/StarDuo.Builder', game.parent, '--output', work/'ready.ipa',
                        '--frameworks', args.frameworks], check=True)
        if local:
            pc_mods.attach(work/'ready.ipa', 'ipa', work/'pc-selected', selected)
        if save_dir:
            pc_saves.attach(work/'ready.ipa', 'ipa', save_dir, farms)
    else:
        print('正在准备 Mac 桌面版…', flush=True)
        desktop = kit/'desktop'
        sys.path.insert(0, str(desktop))
        from pack import package
        package('mac', game, content, desktop/'runtime', work,
                json.loads((desktop/'steam.json').read_bytes()), json.loads((desktop/'content.json').read_bytes()),
                icon=game.parent/'Resources/App.icns', frameworks=work/'frameworks' if keys or local else None,
                saves=save_dir)


def publish(archive, directory, version, target, cancelled):
    # Final copy is exclusive even on filesystems without atomic no-replace rename.
    sys.path.insert(0, str(HERE))
    from naming import available_name
    if not archive.is_file() or not archive.stat().st_size:
        raise ValueError('离线打包未生成有效文件。')
    path = available_name(directory, version, target)
    digest = hashlib.sha256()
    with path.open('xb') as output:
        try:
            with archive.open('rb') as source:
                while chunk := source.read(1024 * 1024):
                    if cancelled():
                        raise SystemExit(130)
                    output.write(chunk)
                    digest.update(chunk)
            output.flush()
            os.fsync(output.fileno())
            with path.open('rb') as copied:
                if digest.digest() != hashlib.file_digest(copied, 'sha256').digest():
                    raise OSError('成品校验失败。')
            if cancelled():
                raise SystemExit(130)
        except BaseException:
            path.unlink(missing_ok=True)
            raise
    print(json.dumps(dict(complete=str(path)), ensure_ascii=False), flush=True)


def main():
    os.umask(0o077)
    if sys.argv[1:2] == ['--scan-pc']:
        sys.path.insert(0, str(HERE))
        import pc_mods
        mods = pc_mods.scan(pc_root(Path(sys.argv[2])), sys.argv[3], sys.argv[4], sys.argv[6:])
        if len(sys.argv) >= 6:
            import pc_saves
            print(json.dumps(dict(mods=mods, issues=pc_mods.assistance(mods), saves=pc_saves.scan(Path(sys.argv[5])))))
        else:
            print(json.dumps(mods))
        return
    # Child workers run in an isolated session. The parent owns the scratch tree.
    child = sys.argv[1:2] == ['--worker']
    argv = sys.argv[3:] if child else sys.argv[1:]
    checking = argv[:1] in (['--check'], ['--prepare'])
    parser = argparse.ArgumentParser()
    if not checking:
        parser.add_argument('game', type=Path)
        parser.add_argument('output_dir', type=Path)
    parser.add_argument('cache', type=Path)
    parser.add_argument('target', choices=('ipa', 'mac'))
    if checking:
        parser.add_argument('frameworks')
    else:
        parser.add_argument('--frameworks', default='none')
        parser.add_argument('--pc-mods', type=Path)
        parser.add_argument('--saves', type=Path, nargs=2, metavar=('SAVES', 'SELECTION'))
    args = parser.parse_args(argv[1:] if checking else argv)
    args.action = argv[0][2:] if checking else 'build'
    args.cache = args.cache.expanduser().resolve()
    if child:
        return worker(args, Path(sys.argv[2]))
    if not checking:
        game, folder = args.game.resolve(), args.output_dir.resolve()
        if not game.is_dir() or not folder.is_dir():
            parser.error('请检查 Steam 游戏目录和成品保存位置。')
        if args.saves and any(p.is_relative_to(args.saves[0].resolve()) for p in (folder, args.cache)):
            parser.error('请把保存位置和缓存设在存档目录之外。')
        if game.name == 'MacOS':
            game = game.parent
        if any(p.is_relative_to(game) for p in (folder, args.cache)):
            parser.error('请把保存位置和缓存设在游戏目录之外。')
    if args.action == 'check':
        with tempfile.TemporaryDirectory(prefix='offline-check-') as temp:
            return worker(args, Path(temp))

    args.cache.mkdir(mode=0o700, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.cache, prefix='offline-run-') as scratch:
        work = Path(scratch)
        env = dict(os.environ, TMPDIR=scratch, PATH='/usr/bin:/bin:/usr/sbin:/sbin',
                   DOTNET_CLI_HOME=scratch, DOTNET_CLI_TELEMETRY_OPTOUT='1',
                   DOTNET_EnableDiagnostics='0')
        for name in ('NODE_OPTIONS', 'NODE_PATH', 'DOTNET_STARTUP_HOOKS', 'DOTNET_ADDITIONAL_DEPS'):
            env.pop(name, None)
        command = [sys.executable, '-IBu', __file__, '--worker', scratch, *argv]
        cancelled = False

        def stop(*_):
            nonlocal cancelled
            cancelled = True

        signal.signal(signal.SIGTERM, stop)
        with subprocess.Popen(command, env=env, start_new_session=True) as process:
            while not cancelled:
                try:
                    code = process.wait(timeout=0.2)
                    break
                except subprocess.TimeoutExpired:
                    continue
            if cancelled:
                try:
                    os.killpg(process.pid, signal.SIGTERM)
                    process.wait(timeout=5)
                except ProcessLookupError:
                    pass
                except subprocess.TimeoutExpired:
                    os.killpg(process.pid, signal.SIGKILL)
                raise SystemExit(130)
        if code or checking:
            raise SystemExit(code)
        version = (work/'source/VERSION').read_text().strip()
        archive = work/('ready.ipa' if args.target == 'ipa' else 'desktop.zip')
        publish(archive, folder, version, args.target, lambda: cancelled)


if __name__ == '__main__':
    try:
        main()
    except (OSError, KeyError, ValueError, subprocess.CalledProcessError, zipfile.BadZipFile) as exc:
        sys.exit('error: ' + str(exc))
