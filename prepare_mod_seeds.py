"""Store bundled Mod entries without an extra deflate pass inside the IPA."""

import argparse
import copy
from pathlib import Path
import shutil
import tempfile
import zipfile


def prepare(source, destination):
    destination.parent.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=destination.parent) as working:
        ready = Path(working) / source.name
        with zipfile.ZipFile(source) as original, zipfile.ZipFile(ready, 'w') as output:
            output.comment = original.comment
            for entry in original.infolist():
                # Copy member metadata as well as the original, CRC-checked
                # bytes. Runtime import still validates paths and manifests.
                stored = copy.copy(entry)
                stored.compress_type = zipfile.ZIP_STORED
                with original.open(entry) as data, output.open(stored, 'w') as target:
                    shutil.copyfileobj(data, target, length=256 * 1024)
        ready.replace(destination)


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--runtime', required=True, type=Path)
    parser.add_argument('--cosmetics', required=True, type=Path)
    parser.add_argument('--output', required=True, type=Path)
    args = parser.parse_args()
    for name in ('ModSeed.zip', 'ModSeed-GMCM.zip'):
        if (args.runtime / name).is_file():
            prepare(args.runtime / name, args.output / name)
    for archive in sorted(args.cosmetics.glob('*.zip')):
        prepare(archive, args.output / 'CosmeticMods' / archive.name)
