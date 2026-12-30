"""Compare the pinned MonoGame reader and its iOS patch on local XNB inputs."""
import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import zipfile

HERE = Path(__file__).resolve().parent
ROOT = HERE.parents[1]
sys.path.insert(0, str(ROOT))
import starduo

parser = argparse.ArgumentParser()
parser.add_argument('--monogame-zip', required=True, type=Path)
parser.add_argument('--content', required=True, type=Path)
parser.add_argument('--artifacts', required=True, type=Path)
parser.add_argument('--dotnet', default='dotnet')
args = parser.parse_args()
out = args.artifacts.resolve()
if out.is_relative_to(ROOT) or out.is_relative_to(args.content.resolve()):
    parser.error('Keep the output outside the source and game directories.')
pin = json.loads((ROOT/'packaging/dependencies.json').read_text())['monogame'][1]
if hashlib.sha256(args.monogame_zip.read_bytes()).hexdigest() != pin:
    parser.error('Use the pinned MonoGame archive from the build cache.')

# Extract just the files touched by the real patch chain and the small decoder.
work = out/'upstream'
work.mkdir(parents=True)
patches = re.findall(r"apply_patch\(framework, '([^']+)', env\)", (ROOT/'starduo.py').read_text())
files = {'MonoGame.Framework/' + name for name in [
    'Content/LzxDecoder.cs', 'Graphics/SurfaceFormat.cs', 'Utilities/ByteBufferPool.cs',
    'Platform/Graphics/Texture2D.OpenGL.cs']}
for patch in patches:
    files.update(line[6:] for line in (ROOT/'patches'/patch).read_text().splitlines()
                 if line.startswith('--- a/'))
with zipfile.ZipFile(args.monogame_zip) as archive:
    prefix = archive.namelist()[0].split('/')[0] + '/'
    members = set(archive.namelist())
    for name in files:
        if prefix + name not in members:
            continue  # Created by an earlier patch in the same chain.
        target = work/name
        target.parent.mkdir(parents=True, exist_ok=True)
        target.write_bytes(archive.read(prefix + name))
mg = work/'MonoGame.Framework'
original = (mg/'Content/ContentReaders/Texture2DReader.cs').read_text()
(out/'Baseline.cs').write_text(original.replace('Texture2DReader', 'BaselineReader'))
for patch in patches:
    starduo.apply_patch(work, patch, {**os.environ, 'STARDUO_BUILD_LOG': str(out/'patches.log')})

# SetData(level, null, ...) must preserve the byte offset on the full-image path.
def require_order(source, *markers):
    for marker in markers:
        _, found, source = source.partition(marker)
        if not found:
            raise ValueError(f'Unexpected MonoGame upload path, missing {marker}')

require_order((mg/'Graphics/Texture2D.cs').read_text(),
              'void SetData<T>(int level, Rectangle? rect, T[] data, int startIndex, int elementCount)',
              'ValidateParams(level, 0, rect, data, startIndex, elementCount, out checkedRect)',
              'var previousSheet = HostedSheetToken;', 'HostedSheetToken = null;',
              'if (rect.HasValue)', 'else', 'PlatformSetData(level, data, startIndex, elementCount);',
              'if (HostedSheetToken != null) previousSheet = null;', 'HostedSheetToken = null;',
              'ObserveSheetUpload(this, level, 0, checkedRect.Width, checkedRect.Height, data, startIndex, elementCount, previousSheet, checkedRect.X, checkedRect.Y)')
gl = (mg/'Platform/Graphics/Texture2D.OpenGL.cs').read_text()
# A raw uploader must never observe a positive name for an unallocated level.
texture = (mg/'Platform/Graphics/Texture.OpenGL.cs').read_text()
bindings = (mg/'Platform/Graphics/TextureCollection.OpenGL.cs').read_text()
require_order(texture, 'int glTexture = -1;', 'void DeleteGLTexture()', 'image.HostedDropPending()')
require_order(gl, 'void PlatformConstruct(', 'this.glTarget = TextureTarget.Texture2D;',
              'if (HostedDelayStorage(', 'GenerateGLTextureIfRequired();')
require_order(bindings, 'GL.ActiveTexture(', 'image.HostedWaiting', 'image.HostedBindAndMaterialize();',
              'GL.BindTexture(bindTarget.Value, bindTexture);')
require_order(gl, 'void PlatformSetDataBody<T>(int level, T[] data, int startIndex, int elementCount)',
              'GCHandle.Alloc(data, GCHandleType.Pinned)', 'startBytes = startIndex * elementSizeInByte',
              'dataHandle.AddrOfPinnedObject().ToInt64() + startBytes', 'GL.TexImage2D(',
              'glFormat, glType, dataPtr)', 'GL.Finish()', 'dataHandle.Free()')
require_order(gl, 'void PlatformSetData<T>(int level, T[] data, int startIndex, int elementCount)',
              'BlockOnUIThread(SetDataState<T>.Action', 'startIndex = startIndex',
              'struct SetDataState<T>', 'PlatformSetDataBody(s.level, s.data, s.startIndex, s.elementCount)')
print('Pinned MonoGame patches applied. GLES upload offset and pinning verified in source.', flush=True)
subprocess.run([args.dotnet, 'build', HERE/'LzxTextureChecks.csproj', '-c', 'Release', '-m:1',
                '--disable-build-servers', '-p:NuGetAudit=false', '--artifacts-path', out,
                f'-p:ReferenceRoot={out}'], check=True)
subprocess.run([args.dotnet, out/'bin/LzxTextureChecks/release/LzxTextureChecks.dll',
                args.content.resolve()], check=True)
