"""Run StarDuo's offline development checks. No device, Steam install or release required."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import time

ROOT = Path(__file__).resolve().parents[1]
if __name__ == '__main__':
    sys.dont_write_bytecode = True
    sys.path.insert(0, str(ROOT))

from scripts.build_identity import clean_commit, release

PROJECTS = ('DesktopModChecks', 'ModRecoveryChecks', 'HostedModPathChecks',
            'FrameBudgetChecks', 'WindowsContentChecks', 'InventoryTouchChecks')
NOT_COVERED = (
    'Devices, simulators, FPS, signing and real application packages',
    'Steam, private Mods, native codecs, prepared assemblies and external fixtures',
    'MapTileChecks, PortableTileChecks, DebrisEventChecks, HostedInputChecks, '
    'ImageOverlayChecks, ModCompatibilityMatrix and native platform checks',
)


def check_names(suite):
    return ('PythonTests',) + {'quick': (), 'core': PROJECTS}[suite]


def new_output(path):
    path = path.expanduser()
    out = path.resolve()
    # Also reject case variants of the checkout on case-insensitive filesystems.
    if path.is_symlink() or any(p.exists() and p.samefile(ROOT) for p in (out, *out.parents)):
        raise ValueError('--out must be a new directory outside the checkout')
    out.mkdir(mode=0o700, parents=True, exist_ok=False)
    return out


FIXTURES = ('STARDUO_ICON_NODE', 'STARDUO_ICON_CONTENT', 'STARDUO_ICON_XNB',
            'STARDUO_TEST_BUILDER', 'STARDUO_EMS_CP_DIR')


def environment(out, local=False):
    # Optional real-game inputs and feature overrides must never change the suite.
    env = {k: v for k, v in os.environ.items() if not k.startswith('STARDUO_')}
    if local:
        for key in FIXTURES:
            if not os.environ.get(key) or not Path(os.environ[key]).exists():
                raise ValueError(f'Set {key} to a matching local fixture')
            env[key] = str(Path(os.environ[key]).resolve())
    scratch = out / 'tmp'
    scratch.mkdir()
    env.update(TMPDIR=str(scratch), TEMP=str(scratch), TMP=str(scratch),
               GIT_OPTIONAL_LOCKS='0', PYTHONDONTWRITEBYTECODE='1',
               DOTNET_CLI_HOME=str(out / 'dotnet-home'), DOTNET_NOLOGO='1',
               DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_GENERATE_ASPNET_CERTIFICATE='false',
               DOTNET_CLI_WORKLOAD_UPDATE_NOTIFY_DISABLE='true', NuGetAudit='false')
    env.setdefault('CLANG_MODULE_CACHE_PATH', str(out / 'clang-modules'))
    packages = Path.home() / '.nuget' / 'packages'
    env.setdefault('NUGET_PACKAGES', str(packages if packages.is_dir() else out / 'packages'))
    return env


def frame_cases(source):
    # Each switch label selects a separate process with fresh static pacing state.
    cases = re.findall(r'^\s*case\s+"([\w-]+)"\s*:', source, re.MULTILINE)
    if not cases or len(set(cases)) != len(cases):
        raise ValueError('Missing or duplicate FrameBudgetChecks cases')
    return cases


def run_command(command, env, log, timeout):
    print('$', *command, file=log, flush=True)
    subprocess.run(command, cwd=ROOT, env=env, stdout=log, stderr=subprocess.STDOUT,
                   stdin=subprocess.DEVNULL, timeout=timeout, check=True)


def python_tests(env, log):
    run_command([sys.executable, '-BES', '-m', 'unittest', 'discover', '-s', 'tests',
                 '-p', 'test_*.py', '-v'], env, log, 300)
    log.seek(0)
    report = log.read()
    count = re.search(r'^Ran (\d+) tests? in ', report, re.MULTILINE)
    skipped = re.search(r'^OK \(skipped=(\d+)\)', report, re.MULTILINE)
    skipped = int(skipped[1]) if skipped else 0
    if not count or int(count[1]) <= skipped:
        raise ValueError('No Python tests ran')
    for module in (p.stem for p in sorted((ROOT / 'tests').glob('test_*.py'))):
        if f'({module}.' not in report:
            raise ValueError(f'unittest did not run {module}')
    omitted = re.findall(r'^(\w+) \([^\n]+\) \.\.\. skipped ', report, re.MULTILINE)
    if len(omitted) != skipped or (skipped and FIXTURES[0] in env):
        raise ValueError('Unexpected skips in the local fixture run')
    return dict(tests=int(count[1]), skipped=skipped, omitted=omitted)


def dotnet_tests(name, dotnet, out, env, log):
    project = ROOT / 'tests' / name
    build = out / 'build'
    # Only the local package cache and SDK packs may satisfy the restore.
    run_command([dotnet, 'build', project / f'{name}.csproj', '-c', 'Release',
                 '--disable-build-servers', '-m:1', '-p:NuGetAudit=false',
                 '--source', out / 'offline', f'-p:StarDuoPrivateBuildRoot={build}'],
                env, log, 300)
    dll = build / 'bin' / name / 'Release' / 'net10.0' / f'{name}.dll'
    if not dll.is_file():
        raise FileNotFoundError(f'Missing test assembly: {dll}')
    if name == 'FrameBudgetChecks':
        cases = frame_cases((project / 'Program.cs').read_text(encoding='utf-8'))
        for case in cases:
            run_command([dotnet, dll, case], env, log, 60)
        return dict(cases=len(cases))
    run_command([dotnet, dll], env, log, 120)
    return {}


def run_check(name, dotnet, out, env):
    path = out / (name + '.log')
    result = dict(name=name, log=path.name)
    start = time.monotonic()
    with path.open('x+', encoding='utf-8', errors='replace') as log:
        try:
            if name == 'PythonTests':
                result.update(python_tests(env, log))
            else:
                result.update(dotnet_tests(name, dotnet, out, env, log))
            result['status'] = 'passed'
        except (OSError, ValueError, subprocess.SubprocessError) as exc:
            result.update(status='failed', error=str(exc))
            print('FAILED', exc, file=log)
    result.update(sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                  seconds=round(time.monotonic() - start, 3))
    print(name, result['status'], path, flush=True)
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--out', required=True, type=Path, help='New folder outside the checkout')
    parser.add_argument('--suite', choices=('quick', 'core'), default='core')
    parser.add_argument('--dotnet', default=os.environ.get('STARDUO_DOTNET', 'dotnet'),
                        help='.NET 10 executable. Set NUGET_PACKAGES to a populated offline cache.')
    parser.add_argument('--with-local-inputs', action='store_true',
                        help='Require the private Steam, builder and Mod fixtures in docs/TESTING.md')
    args = parser.parse_args()
    dotnet = os.path.expanduser(args.dotnet)
    if os.path.dirname(dotnet):
        dotnet = os.path.abspath(dotnet)
    os.environ['GIT_OPTIONAL_LOCKS'] = '0'
    identity = release()
    commit = clean_commit()
    try:
        out = new_output(args.out)
        env = environment(out, args.with_local_inputs)
        env['STARDUO_DOTNET'] = dotnet
    except (ValueError, OSError) as exc:
        parser.error(str(exc))
    uncovered = list(NOT_COVERED)
    if args.with_local_inputs:
        uncovered[1] = 'Full Steam game, in-game Mod behavior, native codecs and prepared assemblies'
    else:
        uncovered.append('Optional icon, custom textures, portable backend and genuine Em’s 1.4 fixture tests')
    if args.suite == 'quick':
        uncovered.extend(PROJECTS)
    else:
        (out / 'offline').mkdir()
    checks = [run_check(name, dotnet, out, env) for name in check_names(args.suite)]
    unchanged = identity == release() and commit == clean_commit()
    if not unchanged:
        print('Build inputs or checkout changed during the run', file=sys.stderr)
    passed = unchanged and all(c['status'] == 'passed' for c in checks)
    summary = dict(schema=1, suite=args.suite, status='passed' if passed else 'failed',
                   **identity, commit=commit, checks=checks, localInputs=args.with_local_inputs,
                   notCovered=uncovered)
    report = out / 'summary.json'
    report.write_text(json.dumps(summary, indent=2, ensure_ascii=False) + '\n', encoding='utf-8')
    print(summary['status'], report)
    return 0 if passed else 1


if __name__ == '__main__':
    sys.exit(main())
