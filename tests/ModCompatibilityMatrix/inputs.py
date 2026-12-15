"""Verify test inputs against the archived bytes. This module never extracts or runs a mod."""
import hashlib
from pathlib import Path
import unicodedata
import zipfile


def _digest(stream):
    return hashlib.file_digest(stream,"sha256").hexdigest()


def _files(folder):
    for item in folder.iterdir():
        if item.is_symlink():
            raise ValueError("reference inside package")
        if item.is_dir():
            yield from _files(item)
        elif item.is_file():
            yield item
        else:
            raise ValueError("not a file")


def verify_package(row, source, package):
    """Call once per input before launching a group. No persistent verification cache."""
    source=Path(source).resolve(strict=True)
    folder=source/f'{int(row["n"]):04d}'
    archive=folder/"case.zip"
    expected=folder/"ModLibrary"/"Packages"/row["entry"]["Key"]
    if (package.resolve(strict=True)!=expected or archive.is_symlink()
            or archive.resolve(strict=True)!=archive or not expected.is_relative_to(folder)):
        raise ValueError("package and receipt mismatch")
    with archive.open("rb") as stream:
        if _digest(stream)!=row["digest"].casefold():
            raise ValueError("zip changed after import")
        stream.seek(0)
        with zipfile.ZipFile(stream) as z:
            prefix="desktop/Mods/Case/"
            actual={}
            for p in _files(package):
                name=unicodedata.normalize("NFC",p.relative_to(package).as_posix())
                if name in actual:
                    raise ValueError("ambiguous filename")
                actual[name]=p
            names=set()
            total=0
            for entry in z.infolist():
                name=unicodedata.normalize("NFC",entry.filename.removeprefix(prefix))
                total+=entry.file_size
                if (not entry.filename.startswith(prefix) or name not in actual or name in names
                        or len(names)>=30000 or total>2*1024**3 or actual[name].stat().st_size!=entry.file_size):
                    raise ValueError("files differ from import archive")
                with z.open(entry) as zipped, actual[name].open("rb") as installed:
                    if _digest(zipped)!=_digest(installed):
                        raise ValueError("package contents have changed")
                names.add(name)
            if names!=actual.keys() or not any(n.casefold()=="manifest.json" for n in names):
                raise ValueError("unlisted or incomplete package")
            return len(names)


def verify_batches(imports, batches):
    checked=set()
    count=0
    for entries in batches.values():
        for entry,path in entries:
            uid=entry["UniqueID"].casefold()
            if uid not in checked:
                row,source=imports[uid]
                count+=verify_package(row,source,path)
                checked.add(uid)
    return len(checked),count
