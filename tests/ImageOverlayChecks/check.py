"""Differential test against the exact pinned SMAPI source, without a GPU."""
from pathlib import Path
import argparse
import hashlib
import json
import os
import subprocess
import zipfile

parser = argparse.ArgumentParser()
parser.add_argument('--game-input-dir', type=Path, required=True)
parser.add_argument('--smapi-source-zip', type=Path, required=True)
parser.add_argument('--dotnet', default='dotnet')
parser.add_argument('--artifacts', type=Path, required=True)
args = parser.parse_args()
here = Path(__file__).resolve().parent
pinned = json.loads((here.parents[1] / 'packaging/dependencies.json').read_bytes())['smapi'][1]
if hashlib.sha256(args.smapi_source_zip.read_bytes()).hexdigest() != pinned:
    raise ValueError("Use the pinned SMAPI source ZIP from the build cache.")
with zipfile.ZipFile(args.smapi_source_zip) as z:
    path, = [n for n in z.namelist() if n.endswith('/src/SMAPI/Framework/Content/AssetDataForImage.cs')]
    path_source = 'src/SMAPI.Toolkit/Utilities/PathUtilities.cs'
    utils, = [n for n in z.namelist() if n.endswith('/' + path_source)]
    code = z.read(utils).decode('utf-8-sig').replace('\r\n', '\n')
    cs = z.read(path).decode('utf-8-sig').replace('\r\n','\n')
start = cs.index('    private void PatchImageImpl(')
method = cs[start:cs.index('\n    }', start) + 6]
method = method.replace('private void PatchImageImpl(', 'internal void PatchImageImpl(')
constant = next(line for line in cs.splitlines() if 'private const byte MinOpacity =' in line)
artifacts = args.artifacts.resolve()
artifacts.mkdir(parents=True, exist_ok=True)
patched = artifacts / path_source
patched.parent.mkdir(parents=True, exist_ok=True)
patched.write_text(code)
subprocess.run(['git', 'apply', '--include=' + path_source, here.parents[1] / 'patches/smapi-ios.patch'],
               cwd=artifacts, check=True, env={**os.environ, 'GIT_CEILING_DIRECTORIES': str(artifacts.parent)})
after = patched.read_text()
if after == code:
    raise RuntimeError('Path optimization missing from the patched toolkit.')
(artifacts / 'OriginalPaths.cs').write_text(code.replace('namespace StardewModdingAPI.Toolkit.Utilities;', 'namespace Original;'))
reference = artifacts / 'Reference.cs'
reference.write_text('''// Extracted only for local tests. See the SMAPI source archive for its license.
using Microsoft.Xna.Framework;
using System.Buffers;
enum PatchMode { Replace, Overlay }
class AssetDataForImage(Texture2D target)
{
    Texture2D Data => target;
''' + constant + '\n' + method + '''
}
static class Reference
{
    internal static void Apply(Texture2D t, Color[] source, int first, Rectangle area)
    {
        int row = first / area.Width;
        new AssetDataForImage(t).PatchImageImpl(source,area.Width,area.Height+row,
            new Rectangle(0,row,area.Width,area.Height),area,PatchMode.Overlay,row);
    }
}
''')
subprocess.run([args.dotnet,'build',here/'ImageOverlayChecks.csproj','-c','Release','-m:1',
                '--disable-build-servers','-p:NuGetAudit=false','--artifacts-path',artifacts,
                f'-p:GameInputDir={args.game_input_dir.resolve()}',f'-p:ReferenceRoot={artifacts}'],check=True)
subprocess.run([args.dotnet,artifacts/'bin/ImageOverlayChecks/release/ImageOverlayChecks.dll'],check=True)
