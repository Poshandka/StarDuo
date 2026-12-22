"""Prepare the pinned macOS build tools in the user's private cache."""
from contextlib import contextmanager
from dataclasses import dataclass
import os
from pathlib import Path
import platform
import re
import shutil
import subprocess
import sys
import tempfile

from scripts.public_inputs import fetch, untar_tool


@dataclass(frozen=True)
class MacToolchain:
    arch: str
    xcode: str
    ios: str
    dotnet: str
    ios_pack: str
    sdk_archive: str
    node_archive: str


def mac_toolchain():
    if sys.platform == 'darwin':
        if platform.machine() == 'arm64':
            return MacToolchain('arm64', '27.2', '27.2', '10.0.404', '27.2.10000', 'sdk', 'node')
        if platform.machine() == 'x86_64':
            return MacToolchain('x64', '26.3', '26.2', '10.0.202', '26.2.10233', 'sdk-osx-x64', 'node-osx-x64')
    raise ValueError('Run this source build on an Intel or Apple silicon Mac. On Windows use starduo.cmd.')


def tool_output(executable, *args, env=None, cwd=None):
    if executable:
        try:
            result = subprocess.run([executable, *args], capture_output=True, text=True, cwd=cwd, timeout=15,
                                    env={**(env if env is not None else os.environ), 'DOTNET_CLI_UI_LANGUAGE': 'en-US',
                                         'DOTNET_NOLOGO': '1', 'DOTNET_CLI_TELEMETRY_OPTOUT': '1'})
            if result.returncode == 0:
                return result.stdout.strip()
        except (OSError, subprocess.TimeoutExpired):
            pass  # A tool from another architecture may be present on PATH.
    return ''


def check_xcode(host):
    version = re.search(r'^Xcode (\d+\.\d+)', tool_output('xcodebuild', '-version'), re.M)
    sdk = tool_output('xcrun', '--sdk', 'iphoneos', '--show-sdk-version')
    # 27.3 ships a newer native SDK. Keep the .NET target and public inputs pinned to 27.2.
    if (host.arch == 'arm64' and host.xcode == host.ios == '27.2' and host.ios_pack == '27.2.10000'
            and version and version[1] == '27.3' and sdk.split('.')[:2] == ['27', '3']):
        return version[1]
    if not version or version[1] != host.xcode or sdk.split('.')[:2] != host.ios.split('.'):
        edition = ' Universal' if host.arch == 'x64' else ''
        raise ValueError(f'Select Xcode {host.xcode}{edition} with the iPhoneOS {host.ios} SDK. '
                         'To select it for this build, set DEVELOPER_DIR to its Contents/Developer directory.')
    return version[1]


@contextmanager
def exclusive(path):
    import fcntl
    path.parent.mkdir(parents=True, exist_ok=True)
    with path.open('a') as handle:
        fcntl.flock(handle, fcntl.LOCK_EX)
        yield


def installed_tool(variable, command):
    supplied = os.getenv(variable)
    return Path(supplied).resolve() if supplied else (
        Path(found).resolve() if (found := shutil.which(command)) else None)


def tool_paths(host):
    return {'dotnet': (host.sdk_archive, Path('dotnet')),
            'node': (host.node_archive, Path(f'node-v22.16.0-darwin-{host.arch}/bin/node'))}


def tool_matches(path, name, host):
    if not path or not path.is_file():
        return False
    if name == 'dotnet':
        return (tool_output(path, '--version') == host.dotnet
                and bool(re.search(rf'^\s*RID:\s*osx-{host.arch}\s*$', tool_output(path, '--info'), re.M)))
    version = tool_output(path, '-p', 'process.arch + "/" + process.versions.node.split(".")[0]')
    arch, _, major = version.partition('/')
    return arch == host.arch and major.isdecimal() and int(major) >= 22


def workload_ready(dotnet, host, env=None):
    if not dotnet:
        return False
    packs = dotnet.parent/'packs'
    required = (('Sdk', 'Sdk/Sdk.props'), ('Ref', 'ref/net10.0/Microsoft.iOS.dll'),
                ('Runtime.ios', 'runtimes/ios/lib/net10.0/Microsoft.iOS.dll'),
                ('Runtime.ios-arm64', 'runtimes/ios-arm64/lib/net10.0/Microsoft.iOS.deps.json'))
    for component, relative in required:
        item = packs/f'Microsoft.iOS.{component}.net10.0_{host.ios}'/host.ios_pack/relative
        if not item.is_file() or not item.stat().st_size:
            return False
    cross = packs/f'Microsoft.NETCore.App.Runtime.AOT.osx-{host.arch}.Cross.ios-arm64'
    if not any(p.is_file() and os.access(p, os.X_OK) for p in cross.glob('10.*/tools/mono-aot-cross')):
        return False
    # 'dotnet workload --version' can rewrite installed pack receipts on first use,
    # even when probing an SDK outside our cache. --info reports the same version read-only.
    info = tool_output(dotnet, '--info', env=env)
    version = re.search(r'^\s*Workload version:\s*(\S+)\s*$', info, re.M)
    return bool(version and version[1] == host.dotnet and re.search(r'^\s*\[ios\]\s*$', info, re.M))


def find_tool(name, host, cache, *, need_ios=False):
    # Both the read-only check and the build must agree on architecture, SDK and workload.
    archive, relative = tool_paths(host)[name]
    local = cache/'tools'/archive/relative
    choices = [installed_tool('STARDUO_' + name.upper(), name)]
    if not local.is_symlink() and not (cache/'tools'/archive).is_symlink():
        choices.append(local)
    found = None
    for path in dict.fromkeys(choices):
        if tool_matches(path, name, host):
            if not need_ios or workload_ready(path, host):
                return path
            found = found or path
    return found


def cached_tool(name, cache, host):
    archive, relative = tool_paths(host)[name]
    tools = cache/'tools'
    tools.mkdir(parents=True, exist_ok=True)
    target = tools/archive
    with exclusive(tools/(archive+'.lock')):
        if target.is_symlink() or (target/relative).is_symlink():
            raise ValueError(f'Unexpected link in {name} cache')
        if not tool_matches(target/relative, name, host):
            with tempfile.TemporaryDirectory(dir=tools) as temporary:
                extracted = Path(temporary)/'unpacked'
                extracted.mkdir()
                untar_tool(fetch(archive, cache/'downloads'), extracted)
                if not tool_matches(extracted/relative, name, host):
                    raise ValueError(f'Cannot run the pinned {name} from its archive')
                # Keep a damaged install for recovery. Never delete a pre-existing directory.
                saved = None
                try:
                    if target.exists():
                        saved = Path(tempfile.mkdtemp(prefix=archive+'-previous-', dir=tools))/archive
                        target.rename(saved)
                    extracted.rename(target)
                except BaseException:
                    if saved and saved.exists() and not target.exists():
                        saved.rename(target)
                    raise
    return target/relative


def setup(cache, *, desktop=False, host=None):
    host = host or mac_toolchain()
    env = dict(os.environ)
    dotnet = find_tool('dotnet', host, cache, need_ios=not desktop) or cached_tool('dotnet', cache, host)
    node = None if desktop else find_tool('node', host, cache) or cached_tool('node', cache, host)
    settings = '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    with exclusive(cache/'tools/nuget-config.lock'):
        # Never replace a user's own NuGet configuration in a selected folder.
        for config in (cache/'nuget.config', cache/'tools/starduo-nuget.config'):
            if config.is_symlink():
                continue
            if not config.exists() or (config.is_file() and config.stat().st_size == len(settings)
                                       and config.read_bytes() == settings.encode()):
                break
        else:
            raise ValueError('Choose a separate build cache to avoid replacing an unrelated NuGet configuration.')
        if not config.exists():
            with tempfile.NamedTemporaryFile(mode='w', dir=config.parent, delete=False) as temp:
                temp.write(settings)
            Path(temp.name).replace(config)
    env.update(DOTNET_ROOT=str(dotnet.parent), STARDUO_DOTNET_ROOT=str(dotnet.parent),
               DOTNET_CLI_HOME=str(cache/('dotnet-home' if host.arch == 'arm64' else 'dotnet-home-x64')),
               NUGET_PACKAGES=str(cache/'packages'), StarDuoIosSdkVersion=host.ios,
               RestoreConfigFile=str(config), DOTNET_NOLOGO='1', DOTNET_CLI_TELEMETRY_OPTOUT='1',
               DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true',
               DOTNET_CLI_UI_LANGUAGE='en-US', NuGetAudit='false')
    if desktop:
        return dotnet, None, env
    with exclusive(cache/'tools'/f'ios-workload-{host.arch}.lock'):
        if not workload_ready(dotnet, host, env):
            # Only the pinned, cached SDK is eligible for changes.
            dotnet = cached_tool('dotnet', cache, host)
            env.update(DOTNET_ROOT=str(dotnet.parent), STARDUO_DOTNET_ROOT=str(dotnet.parent))
            if not workload_ready(dotnet, host, env):
                print('Installing the .NET iOS workload in the local cache', flush=True)
                subprocess.run([dotnet, 'workload', 'install', 'ios', '--version', host.dotnet,
                                '--configfile', config], cwd=cache, env=env, check=True)
                if not workload_ready(dotnet, host, env):
                    # The manifest can survive an interrupted installation even if a pack is missing.
                    subprocess.run([dotnet, 'workload', 'repair', '--configfile', config],
                                   cwd=cache, env=env, check=True)
                if not workload_ready(dotnet, host, env):
                    raise ValueError(f'Expected workload {host.dotnet} and iOS SDK pack {host.ios_pack}.')
    return dotnet, node, env
