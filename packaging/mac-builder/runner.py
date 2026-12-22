"""Private GUI adapter. Each run builds from a fresh copy of the bundled public source."""
import argparse
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tempfile
import zipfile


def available_name(directory, version, target):
    suffix = {'ipa': '.ipa', 'mac': '-Mac.zip'}[target]
    first = directory / ('Stardew-' + version + suffix)
    result = first
    number = 2
    while os.path.lexists(result):
        result = first.with_stem(f'{first.stem} ({number})')
        number += 1
    return result


def launch(source, game, output, cache, target, frameworks, action=None):
    # The existing CLI owns version checks, downloads, signatures and no-clobber delivery.
    env = dict(os.environ, STARDUO_GUI_PROGRESS='1', PYTHONDONTWRITEBYTECODE='1',
               PYTHONNOUSERSITE='1', TMPDIR=str(source.parent / 'tmp'),
               CLANG_MODULE_CACHE_PATH=os.environ.get('CLANG_MODULE_CACHE_PATH') or str(cache / 'clang-modules'))
    Path(env['TMPDIR']).mkdir()
    tools = source.parent / 'bin'
    tools.mkdir()
    (tools / 'python3').symlink_to(sys.executable)
    env['PATH'] = str(tools) + os.pathsep + env['PATH']
    if action:
        # Isolate first-run SDK probes, including when there is no cache yet.
        env.update(DOTNET_CLI_HOME=env['TMPDIR'], DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
                   DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true')
        command = [sys.executable, '-IBu', 'scripts/mac_environment.py', action, str(cache), target, frameworks]
    else:
        command = [sys.executable, '-Bu', 'starduo.py', str(game), '--cache', str(cache), '-o', str(output)]
        if target == 'mac':
            command.append('--desktop')
        if frameworks is not None:
            command += ['--frameworks', frameworks]
    # A signal handler must not re-enter Popen.wait() while it holds the waitpid lock.
    stopped = False

    def request_stop(*_):
        nonlocal stopped
        stopped = True

    previous = signal.signal(signal.SIGTERM, request_stop)
    try:
        with subprocess.Popen(command, cwd=source, env=env, start_new_session=True) as task:
            while not stopped:
                try:
                    code = task.wait(timeout=0.25)
                    break
                except subprocess.TimeoutExpired:
                    continue
            if stopped:
                try:
                    os.killpg(task.pid, signal.SIGTERM)
                    try:
                        task.wait(timeout=6)
                    except subprocess.TimeoutExpired:
                        os.killpg(task.pid, signal.SIGKILL)
                        task.wait()
                except ProcessLookupError:
                    pass
                raise SystemExit(130)
    finally:
        signal.signal(signal.SIGTERM, previous)
    if action:
        raise SystemExit(code)
    if code or not output.is_file() or not output.stat().st_size:
        raise SystemExit(code or 1)
    print(json.dumps({'complete': str(output)}), flush=True)


def environment(action):
    parser = argparse.ArgumentParser()
    parser.add_argument('cache', type=Path)
    parser.add_argument('target', choices=['ipa', 'mac'])
    parser.add_argument('frameworks')
    args = parser.parse_args(sys.argv[2:])
    with tempfile.TemporaryDirectory(prefix='builder-check-') as scratch:
        source = Path(scratch) / 'source'
        with zipfile.ZipFile(Path(__file__).with_name('Source.zip')) as archive:
            for name in ('scripts/mac_environment.py', 'scripts/local_toolchain.py', 'scripts/public_inputs.py',
                         'packaging/dependencies.json', 'Vendor/lz4/source.json'):
                archive.extract(name, source)
        launch(source, None, None, args.cache.expanduser().resolve(), args.target, args.frameworks, action)


def main():
    os.umask(0o077)
    if sys.argv[1:2] in (['--check'], ['--prepare']):
        return environment(sys.argv[1][2:])
    parser = argparse.ArgumentParser()
    parser.add_argument('game', type=Path)
    parser.add_argument('output_dir', type=Path)
    parser.add_argument('cache', type=Path)
    parser.add_argument('target', choices=['ipa', 'mac'])
    parser.add_argument('--frameworks')
    args = parser.parse_args()
    game, folder, cache = (p.resolve() for p in (args.game, args.output_dir, args.cache))
    if not game.is_dir():
        parser.error('找不到 Steam 游戏目录，请重新选择。')
    if any(p.is_relative_to(game) for p in (folder, cache)):
        parser.error('请把保存位置和缓存设在游戏目录之外。')
    if not folder.is_dir():
        parser.error('找不到保存位置，请重新选择。')
    if not cache.parent.is_dir() and not cache.exists():
        parser.error('找不到缓存目录所在的磁盘，请重新选择。')
    cache.mkdir(mode=0o700, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=cache, prefix='builder-') as scratch:
        source = Path(scratch) / 'source'
        with zipfile.ZipFile(Path(__file__).with_name('Source.zip')) as archive:
            archive.extractall(source)
        version = (source / 'VERSION').read_text().strip()
        output = available_name(folder, version, args.target)
        launch(source, game, output, cache, args.target, args.frameworks)


if __name__ == '__main__':
    try:
        main()
    except (OSError, zipfile.BadZipFile) as exc:
        sys.exit(f'打包助手无法读写文件，请检查路径、权限和磁盘空间。{exc}')
