"""Compare emitted sites using both supported local Steam installs, outside the repo."""
import argparse
import json
import shutil
import subprocess
import tempfile
from pathlib import Path


def check(tool, mac, windows, work):
    for root in (Path(__file__).resolve().parents[2], mac, windows):
        if work.is_relative_to(root):
            raise ValueError("Use a private scratch directory outside the repository and game trees.")
    with tempfile.TemporaryDirectory(dir=work) as tmp:
        folder = Path(tmp)
        def sites(source, label):
            output = subprocess.check_output(
                ["dotnet", tool, "instrument", source, folder / f"{label}.dll"], text=True)
            return json.loads(output)["debrisSites"]

        left = sites(mac / "Stardew Valley.dll", "mac")
        right = sites(windows / "Stardew Valley.dll", "windows")
        expected = dict(verifiedCore=True, capacity=2, collector=1, centre=1, bounds=1,
                        bounce=1, resting=1, position=1)
        if left != expected or right != left:
            raise AssertionError((left, right))

        # Preserve the MVID while invalidating the original digest. Only the
        # disposable input changes. Generic hooks still have their own guards.
        private = folder / "input"
        private.mkdir()
        for dll in windows.glob("*.dll"):
            shutil.copyfile(dll, private / dll.name)
        altered = private / "Stardew Valley.dll"
        with altered.open("ab") as out:
            out.write(b"identity-test")
        other = sites(altered, "other")
        if other["verifiedCore"] or other["resting"] or other["position"]:
            raise AssertionError(other)
        print("PASS two verified cores, matching debris sites, changed input rejected")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for name in ("tool", "mac", "windows", "work"):
        parser.add_argument(name, type=Path)
    check(*(p.resolve(strict=True) for p in vars(parser.parse_args()).values()))
