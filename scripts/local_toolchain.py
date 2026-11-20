"""Prepare the pinned macOS build tools in the user's private cache."""
from contextlib import contextmanager
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

from public_inputs import fetch, untar_tool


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


def setup(cache, *, desktop=False):
    env = dict(os.environ)
    dotnet = installed_tool('STARDUO_DOTNET', 'dotnet')
    if not dotnet or subprocess.run([dotnet, '--version'], capture_output=True, text=True).stdout.strip() != '10.0.404':
        dotnet = cached_tool('sdk', Path('dotnet'), cache)
    node = installed_tool('STARDUO_NODE', 'node')
    if not desktop and (not node or int(subprocess.check_output([node, '-p', 'process.versions.node.split(".")[0]'], text=True)) < 22):
        node = cached_tool('node', Path('node-v22.16.0-darwin-arm64/bin/node'), cache)

    config = cache/'nuget.config'
    settings = '<configuration><packageSources><clear/><add key="nuget.org" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n'
    with exclusive(cache/'tools/nuget-config.lock'):
        if not config.is_file() or config.read_text() != settings:
            with tempfile.NamedTemporaryFile(mode='w', dir=cache, delete=False) as temp:
                temp.write(settings)
            Path(temp.name).replace(config)
    env.update(DOTNET_ROOT=str(dotnet.parent), STARDUO_DOTNET_ROOT=str(dotnet.parent),
               DOTNET_CLI_HOME=str(cache/'dotnet-home'), NUGET_PACKAGES=str(cache/'packages'),
               RestoreConfigFile=str(config), DOTNET_NOLOGO='1', DOTNET_CLI_TELEMETRY_OPTOUT='1',
               DOTNET_GENERATE_ASPNET_CERTIFICATE='false', DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true',
               DOTNET_CLI_UI_LANGUAGE='en-US', NuGetAudit='false')
    if desktop:
        return dotnet, None, env
    with exclusive(cache/'tools/ios-workload.lock'):
        packs = dotnet.parent/'packs/Microsoft.iOS.Sdk.net10.0_27.2'
        if not (packs/'27.2.10000').is_dir():
            # An installed SDK can be read-only. Use our own copy to install a workload.
            user_sdk = cached_tool('sdk',Path('dotnet'),cache)
            dotnet = user_sdk
            env.update(DOTNET_ROOT=str(dotnet.parent),STARDUO_DOTNET_ROOT=str(dotnet.parent))
            if not (dotnet.parent/'packs/Microsoft.iOS.Sdk.net10.0_27.2/27.2.10000').is_dir():
                print('Installing the .NET iOS workload in the local cache', flush=True)
                subprocess.run([dotnet, 'workload', 'install', 'ios', '--version', '10.0.404',
                                '--configfile', config], cwd=cache, env=env, check=True)
    return dotnet, node, env
