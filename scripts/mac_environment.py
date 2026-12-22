"""Check the Mac builder prerequisites, optionally populating only its own cache."""
import argparse
import json
import os
from pathlib import Path
import signal
import subprocess
import sys
import tarfile

if __name__ == '__main__':
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from scripts.local_toolchain import (check_xcode, find_tool, mac_toolchain, setup, tool_output,
                                     tool_paths, workload_ready)
from scripts.public_inputs import (FRAMEWORK_IDS, FRAMEWORK_PINS, IPA_INPUTS, MAC_INPUTS, PINS,
                                   fetch_all, parse_frameworks, verified_download)

LABELS = {'cp': 'Content Patcher', 'spacecore': 'SpaceCore', 'gmcm': 'GMCM'}
ERRORS = (OSError, ValueError, subprocess.SubprocessError, tarfile.TarError)


def item(key, label, state, detail):
    return dict(id=key, label=label, state=state, detail=detail)


def apple_tools(host, desktop):
    label = 'Mac 开发工具' if desktop else 'Xcode 与 iPhoneOS SDK'
    hint = ('请安装 Xcode 命令行工具' if desktop else
            '需要 Xcode 27.2 或 27.3 和对应 iPhoneOS SDK' if host.arch == 'arm64' else
            '需要 Xcode 26.3 Universal 和 iPhoneOS 26.2 SDK')
    # Avoid invoking the OS developer tool installation prompt during an automatic check.
    if not tool_output('xcode-select', '-p'):
        return item('xcode', label, 'manual', hint)
    for executable in ('git', 'clang', 'clang++'):
        if not tool_output('xcrun', '--find', executable):
            return item('xcode', label, 'manual', hint)
    if desktop:
        if not tool_output('xcrun', '--sdk', 'macosx', '--show-sdk-version'):
            return item('xcode', label, 'manual', '请安装 macOS SDK')
        return item('xcode', label, 'ready', '已找到 Git、Clang 和 macOS SDK')
    try:
        version = check_xcode(host)
    except ValueError:
        return item('xcode', label, 'manual', hint)
    try:
        subprocess.run(['xcodebuild', '-checkFirstLaunchStatus'], capture_output=True, timeout=15, check=True)
    except (OSError, subprocess.SubprocessError):
        return item('xcode', label, 'manual', f'请打开 Xcode {version} 完成首次设置')
    sdk = version if host.arch == 'arm64' else host.ios
    return item('xcode', label, 'ready', f'Xcode {version} · iPhoneOS {sdk}')


def tool_items(host, cache, desktop):
    for key in (('dotnet',) if desktop else ('dotnet', 'node')):
        label = f'.NET SDK {host.dotnet}' if key == 'dotnet' else 'Node.js 22+'
        tool = find_tool(key, host, cache, need_ios=not desktop and key == 'dotnet')
        if tool:
            yield item(key, label, 'ready', '已就绪')
        elif (cache/'tools'/tool_paths(host)[key][0]).exists():
            yield item(key, label, 'invalid', '缓存缺失文件或版本不匹配')
        else:
            yield item(key, label, 'missing', '可下载到构建缓存')
        if key == 'dotnet' and not desktop:
            available = workload_ready(tool, host)
            yield item('ios', '.NET iOS 工作负载', 'ready' if available else 'missing',
                       host.ios_pack if available else '需要安装或修复')


def cached_inputs(cache, key, label, names):
    found = 0
    invalid = False
    for name in names:
        path = cache/'downloads'/PINS[name][1]
        if verified_download(name, path):
            found += 1
        elif path.exists():
            invalid = True
    if invalid:
        return item(key, label, 'invalid', '校验失败，需要重新下载')
    if found != len(names):
        missing = len(names) - found
        return item(key, label, 'missing', f'需下载 {missing} 项' if key == 'sources' else '需下载')
    return item(key, label, 'ready', '已校验')


def evaluate(cache, desktop, frameworks, prepare):
    host = mac_toolchain()
    items = [apple_tools(host, desktop)]
    sources = MAC_INPUTS if desktop else IPA_INPUTS
    mods = {k: FRAMEWORK_PINS[FRAMEWORK_IDS[k]] for k in frameworks}
    ancestor = next(p for p in (cache, *cache.parents) if p.exists())
    if (not ancestor.is_dir() or not os.access(ancestor, os.W_OK | os.X_OK)
            or any((cache/n).is_symlink() or ((cache/n).exists() and not (cache/n).is_dir())
                   for n in ('downloads', 'tools'))):
        return items + [item('cache', '构建缓存', 'manual', '请选择可写入的独立缓存文件夹')]
    failures = []
    if prepare:
        cache.mkdir(mode=0o700, parents=True, exist_ok=True)
        # Workload downloads can be large. Use the chosen volume for their temporary files.
        os.environ['TMPDIR'] = str(cache)
        for label, action in (
            ('公开依赖', lambda: fetch_all((*sources, *mods.values()), cache/'downloads')),
            ('构建工具', lambda: setup(cache, desktop=desktop, host=host)),
        ):
            try:
                print('正在准备' + label + '…', flush=True)
                action()
            except ERRORS as error:
                # A failed download must not suppress the other independent checks.
                print(f'{label}: {error}', file=sys.stderr, flush=True)
                failures.append(label)
    items.extend(tool_items(host, cache, desktop))
    items.append(cached_inputs(cache, 'sources', '公开构建依赖', sources))
    items.extend(cached_inputs(cache, key, LABELS[key], [name]) for key, name in mods.items())
    if failures:
        for result in items:
            if result['state'] in ('invalid', 'missing'):
                result['detail'] = '补齐失败，请检查网络与缓存后重试'
        if not any(row['state'] in ('invalid', 'missing') for row in items):
            items.append(item('cache', '构建缓存', 'invalid', '写入失败，请检查磁盘空间和权限'))
    return items


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('action', choices=('check', 'prepare'))
    parser.add_argument('cache', type=Path)
    parser.add_argument('target', choices=('ipa', 'mac'))
    parser.add_argument('frameworks')
    args = parser.parse_args()
    try:
        keys = parse_frameworks(args.frameworks)
    except ValueError as error:
        parser.error(str(error))
    signal.signal(signal.SIGTERM, lambda *_: sys.exit(130))
    try:
        items = evaluate(args.cache, args.target == 'mac', keys, args.action == 'prepare')
    except ERRORS as error:
        print(str(error), file=sys.stderr, flush=True)
        items = [item('cache', '构建缓存', 'manual', '请检查磁盘空间和缓存文件夹权限')]
    print(json.dumps(dict(ready=all(i['state'] == 'ready' for i in items), items=items),
                     ensure_ascii=False), flush=True)


if __name__ == '__main__':
    main()
