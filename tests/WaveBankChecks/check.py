"""Exercise the real iOS XACT patch and RTAP decoder without any audio device."""
import argparse
import json
import os
from pathlib import Path
import re
import subprocess
import sys

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
import starduo

parser = argparse.ArgumentParser()
parser.add_argument('--cache', type=Path, required=True)
parser.add_argument('--out', type=Path, required=True)
parser.add_argument('--bundle', type=Path, help='Optional private app or runtime bundle with GameRuntime/Content/XACT')
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
out = args.out.resolve()
if out.is_relative_to(ROOT) or (args.bundle and out.is_relative_to(args.bundle.resolve())):
    parser.error('Use a new output directory outside the source tree and bundle.')
pin = json.loads((ROOT / 'packaging/dependencies.json').read_text())['monogame'][1]
archive = args.cache.resolve() / 'downloads' / pin
if starduo.sha256(archive) != pin:
    parser.error('Unexpected MonoGame archive.')
out.mkdir(parents=True)
work = out / 'upstream'
starduo.unzip(archive, work)
patches = re.findall(r"apply_patch\(framework, '([^']+)', env\)", (ROOT / 'starduo.py').read_text())
if 'monogame-wavebank.patch' not in patches:
    parser.error('Wave bank patch missing in the real build path.')
for patch in patches:
    starduo.apply_patch(work, patch, {**os.environ, 'STARDUO_BUILD_LOG': str(out / 'patches.log')})
subprocess.run([args.dotnet, 'build', HERE / 'WaveBankChecks.csproj', '-c', 'Release', '-m:1',
                '--disable-build-servers', '-p:NuGetAudit=false', '--artifacts-path', out,
                f'-p:MonoGameSource={work / "MonoGame.Framework"}'], check=True)
cmd = [args.dotnet, out / 'bin/WaveBankChecks/release/WaveBankChecks.dll']
if args.bundle:
    cmd.append(args.bundle.resolve())
# Put disposable clones next to the build on external development disks.
subprocess.run(cmd, check=True, env={**os.environ, 'TMPDIR': str(out)})
