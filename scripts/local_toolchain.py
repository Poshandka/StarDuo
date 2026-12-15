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
            result = subprocess.run([executable, *args], capture_output=True, text=True, cwd=cwd,
                                    env={**(env if env is not None else os.environ), 'DOTNET_CLI_UI_LANGUAGE': 'en-US',
                                         'DOTNET_NOLOGO': '1', 'DOTNET_CLI_TELEMETRY_OPTOUT': '1'})
            if result.returncode == 0:
                return result.stdout.strip()
        except OSError:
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


def cached_tool(name, relative_path, cache):
    tools = cache/'tools'
    tools.mkdir(parents=True, exist_ok=True)
    target = tools/name
    with exclusive(tools/(name+'.lock')):
        if not (target/relative_path).is_file():
            with tempfile.TemporaryDirectory(dir=tools) as temporary:
                extracted = Path(temporary)/'unpacked'
                extracted.mkdir()
                untar_tool(fetch(name, cache/'downloads'), extracted)
                if not (extracted/relative_path).is_file():
                    raise ValueError(f'Cannot find the pinned {name} in its archive')
                extracted.rename(target)
    return (target/relative_path).resolve()


def setup(cache, *, desktop=False, host=None):
    host = host or mac_toolchain()
    env = dict(os.environ)
    dotnet = installed_tool('STARDUO_DOTNET', 'dotnet')
    if (tool_output(dotnet, '--version') != host.dotnet or
            not re.search(rf'^\s*RID:\s*osx-{host.arch}\s*$', tool_output(dotnet, '--info'), re.M)):
        dotnet = cached_tool(host.sdk_archive, Path('dotnet'), cache)
    node = None
    if not desktop:
        node = installed_tool('STARDUO_NODE', 'node')
        version = tool_output(node, '-p', 'process.arch + "/" + process.versions.node.split(".")[0]')
        node_arch, _, major = version.partition('/')
        if node_arch != host.arch or not major.isdecimal() or int(major) < 22:
            node = cached_tool(host.node_archive, Path(f'node-v22.16.0-darwin-{host.arch}/bin/node'), cache)

    config = cache/'nuget.config'
    settings = '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    with exclusive(cache/'tools/nuget-config.lock'):
        if not config.is_file() or config.read_text() != settings:
            with tempfile.NamedTemporaryFile(mode='w', dir=cache, delete=False) as temp:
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
    pack = Path('packs') / f'Microsoft.iOS.Sdk.net10.0_{host.ios}' / host.ios_pack

    def workload_ready(executable):
        return ((executable.parent/pack).is_dir() and
                tool_output(executable, 'workload', '--version', env=env, cwd=cache) == host.dotnet)

    with exclusive(cache/'tools'/f'ios-workload-{host.arch}.lock'):
        if not workload_ready(dotnet):
            # An installed SDK can be read-only. Use our own copy to install a workload.
            dotnet = cached_tool(host.sdk_archive, Path('dotnet'), cache)
            env.update(DOTNET_ROOT=str(dotnet.parent),STARDUO_DOTNET_ROOT=str(dotnet.parent))
            if not workload_ready(dotnet):
                print('Installing the .NET iOS workload in the local cache', flush=True)
                subprocess.run([dotnet, 'workload', 'install', 'ios', '--version', host.dotnet,
                                '--configfile', config], cwd=cache, env=env, check=True)
                if not workload_ready(dotnet):
                    raise ValueError(f'Expected workload {host.dotnet} and iOS SDK pack {host.ios_pack}.')
    return dotnet, node, env
