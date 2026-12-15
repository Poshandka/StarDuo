"""Prepare a private copy of Integrated Minecarts for the all-water Town map.

Never modifies an installed pack. Content Patcher evaluates HasMod each launch,
so normal Town edits return when Tsunami is disabled.
"""
import argparse
from hashlib import sha256
from pathlib import Path
import json
import shutil
import tempfile


TOWN = "9be634b9d5fe9cdf5f51634faf0a93d13684c1389a89be66196cd63c0a1caa08"
FLOOD = "f8daba42e18c2da6439ee744ddb4a5a6903a406de8bcb663a13d8d0315c0ff55"
CARTS = "199ad273488dc52b4d4ba3e5c35efd08cfc026f572214b2957a9d216657cb799"
# UTF-8, normalized newlines. These are JSONC files. Do not reserialize
# comments or attempt substitutions against a different set of map edits.
FILES = {
    "lighting.json": ("6a907cc1534e755bf91d51dd019db29dc77608a8c9ef51ceeb066b3196efabab", 1),
    "mapedits.json": ("3fe9b77d1124787df9c765dffd9ee5ed4c13a8ee9a646b026679ed430cd23e27", 3),
    "destinations.json": ("e3af7515ff4b6d902c5fe09b92c6e7d7f9b5c6d3472f253e947287630dcd45b2", 3),
}


def adapt(name: str, source: str) -> str:
    checksum, expected = FILES[name]
    if sha256(source.encode()).hexdigest() != checksum:
        raise ValueError(f"未验证的矿车文件 {name}，保留原包。")
    changes = 0
    for flag in ("EnableTown", "Enablejibb.CommunityCenter"):
        condition = f'"{flag}": true'
        changes += source.count(condition)
        source = source.replace(condition, '"HasMod |contains=Jessebot.Tsunami": false, ' + condition)
    if changes != expected:
        raise ValueError("矿车补丁条件数量不符。")
    if name == "destinations.json":
        # Town is also supplied by the vanilla minecart network. Just
        # skipping the map edit would leave an arrival point in deep water.
        before, after = source.rsplit("]", 1)
        separator = "" if before.rstrip().endswith(",") else ","
        source = before + separator + json.dumps({
            "LogName": "StarDuo.FloodedTown",
            "Action": "EditData",
            "Target": "Data/Minecarts",
            "TargetField": ["Default", "Destinations"],
            "Entries": {"Town": None, "jibb.CommunityCenter": None},
            "When": {"HasMod |contains=Jessebot.Tsunami": True},
            "Priority": "Late",
        }, indent=4) + "]" + after
    return source


def prepare(carts: Path, tsunami: Path, output: Path) -> None:
    for folder in (carts, tsunami):
        if folder.is_symlink() or any(p.is_symlink() for p in folder.rglob("*")):
            raise ValueError("请使用解压后的独立目录。")
        if output.resolve().is_relative_to(folder.resolve()):
            raise ValueError("请在原包之外指定新目录。")
    if output.exists() or output.is_symlink():
        raise FileExistsError(output)
    for folder, expected in ((tsunami, FLOOD), (carts, CARTS)):
        content = (folder / "content.json").read_text(encoding="utf-8-sig")
        if sha256(content.encode()).hexdigest() != expected:
            raise ValueError("内容包版本或加载条件与已验证样本不同。")
    if sha256((tsunami / "assets/Town.tbin").read_bytes()).hexdigest() != TOWN:
        raise ValueError("小镇地图与已验证的全水域版本不同。")
    copies = {name: adapt(name, (carts / "code" / name).read_text(encoding="utf-8-sig")) for name in FILES}
    with tempfile.TemporaryDirectory(dir=output.parent) as work:
        staged = Path(work) / "copy"
        shutil.copytree(carts, staged)
        for name, value in copies.items():
            (staged / "code" / name).write_text(value, encoding="utf-8")
        staged.rename(output)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    for arg in ("carts", "tsunami", "output"):
        parser.add_argument(arg, type=Path)
    opts = parser.parse_args()
    prepare(opts.carts, opts.tsunami, opts.output)
