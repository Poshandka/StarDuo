"""Inspect local overnight saves and copy only the selected, verified files."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import shutil
import sys
import unicodedata
import xml.parsers.expat as expat
import zipfile

if __package__:
    from .pc_mods import GAME, check_path, local_path
else:
    # Windows embedded Python runs with -I. Only import from the signed/checked kit.
    sys.path.insert(0, str(Path(__file__).resolve().parent))
    from pc_mods import GAME, check_path, local_path

SLOT = re.compile(r'[^.\\/:*?"<>|\x00-\x1f][^\\/:*?"<>|\x00-\x1f]*_[0-9]+')
EXTRAS = ('spacecore-serialization.json',)
LIMIT = 128 * 1024 * 1024


def version(value):
    parts = re.match(r'(\d+)\.(\d+)\.(\d+)', value)
    return tuple(map(int, parts.groups())) if parts else ()


def header(path, root):
    """Validate the entire XML stream. Extract only short fields needed for the picker."""
    parser = expat.ParserCreate()
    stack, fields = [], {}
    prefix = ('SaveGame', 'player') if root == 'SaveGame' else ('Farmer',)
    wanted = {prefix + (k,) for k in ('name', 'farmName', 'UniqueMultiplayerID')}
    wanted.add((root, 'gameVersion'))

    def start(name, attrs):
        if not stack and name != root or len(stack) >= 256:
            raise ValueError('存档结构异常')
        stack.append(name)
        if tuple(stack) in wanted:
            fields[name] = ''

    def text(chunk):
        if tuple(stack) in wanted:
            fields[stack[-1]] = (fields[stack[-1]] + chunk)[:256]

    def reject(*_):
        raise ValueError('存档包含不支持的文档类型')

    parser.StartElementHandler = start
    parser.EndElementHandler = lambda _: stack.pop()
    parser.CharacterDataHandler = text
    parser.StartDoctypeDeclHandler = reject
    with path.open('rb') as stream:
        parser.ParseFile(stream)
    fields = {k: v.strip() for k, v in fields.items()}
    if not fields.get('name'):
        raise ValueError('缺少角色信息')
    if version(fields.get('gameVersion', '')) > version(GAME):
        raise ValueError('存档来自更新版本的游戏')
    return fields


def snapshot(folder):
    check_path(folder, folder=True)
    items = {}
    for name in (folder.name, 'SaveGameInfo', *EXTRAS):
        try:
            info = check_path(folder/name)
        except FileNotFoundError:
            if name in EXTRAS:
                continue
            raise ValueError('缺少 ' + name) from None
        if info.st_size <= 0 or info.st_size > LIMIT:
            raise ValueError('存档文件为空或过大')
        items[name] = (info.st_size, info.st_mtime_ns, info.st_ino)
    return items


def inspect(folder):
    before = snapshot(folder)
    main = header(folder/folder.name, 'SaveGame')
    info = header(folder/'SaveGameInfo', 'Farmer')
    for field in ('name', 'UniqueMultiplayerID'):
        if main.get(field) and info.get(field) and main[field] != info[field]:
            raise ValueError('主存档与 SaveGameInfo 的角色不一致')
    if before != snapshot(folder):
        raise ValueError('正在保存，请退出游戏后重新扫描')
    return main, before


def scan(root):
    root = local_path(root)
    try:
        check_path(root, folder=True)
    except FileNotFoundError:
        return []
    rows, seen = [], {}
    for folder in sorted(root.iterdir(), key=lambda f: f.name.casefold()):
        slot = folder.name
        if not SLOT.fullmatch(slot):
            continue
        row = dict(id=slot, name=slot, key='!'+slot, path=slot, version='', config=False,
                   needs=[], blocked=True, note='')
        rows.append(row)
        identity = unicodedata.normalize('NFC', slot).casefold()
        if identity in seen:
            seen[identity].update(blocked=True, note='存档目录重名')
            row.update(note='存档目录重名')
            continue
        seen[identity] = row
        try:
            main, files = inspect(folder)
            farm = main.get('farmName')
            row.update(name=main['name'] + (' · ' + farm if farm else ''), blocked=False,
                       key=hashlib.sha256(slot.encode()).hexdigest(), version=main.get('gameVersion', ''),
                       note='过夜存档' + (' · 含 SpaceCore 数据' if len(files) > 2 else ''),
                       config=len(files) > 2)
        except (ValueError, OSError, expat.ExpatError, LookupError) as exc:
            row['note'] = str(exc) if isinstance(exc, ValueError) else '文件损坏或无法读取'
    return rows


def stage(root, selection, out):
    if not isinstance(selection, list) or not all(isinstance(k, str) for k in selection):
        raise ValueError('无效的存档选择')
    root, out = local_path(root), local_path(out)
    if out.resolve().is_relative_to(root.resolve()):
        raise ValueError('请将输出和缓存放在存档目录外')
    rows = {r['key']: r for r in scan(root) if not r['blocked']}
    if len(set(selection)) != len(selection) or not set(selection).issubset(rows):
        raise ValueError('所选存档已变化或不完整，请重新扫描')
    out.mkdir(mode=0o700)
    for key in selection:
        slot = rows[key]['id']
        source, dest = root/slot, out/slot
        dest.mkdir(mode=0o700)
        before = snapshot(source)
        for name in before:
            with (source/name).open('rb') as src, (dest/name).open('xb') as dst:
                shutil.copyfileobj(src, dst)
        inspect(dest)
        if before != snapshot(source) or any(digest(source/n) != digest(dest/n) for n in before):
            raise ValueError('复制时存档发生变化，请退出游戏后重试')


def digest(path):
    with path.open('rb') as f:
        return hashlib.file_digest(f, 'sha256').digest()


def attach(archive, target, staged, selection):
    """Only called on the builder's new private archive, before publishing it."""
    archive, staged = local_path(archive), local_path(staged)
    rows = scan(staged)
    if not rows or any(r['blocked'] for r in rows) or sorted(r['key'] for r in rows) != sorted(selection):
        raise ValueError('待写入存档与勾选项不符')
    files = {}
    with zipfile.ZipFile(archive, 'a', zipfile.ZIP_DEFLATED, compresslevel=4) as z:
        names = z.namelist()
        bases = [n[:-len('Info.plist')] for n in names if re.fullmatch(r'Payload/[^/]+\.app/Info\.plist', n)]
        if target == 'ipa' and len(bases) == 1:
            base = bases[0]
        elif target == 'windows' and 'Stardew/Stardew.exe' in names:
            base = 'Stardew/'
        else:
            raise ValueError('成品目录不符合预期')
        prefix = base + 'BundledSaves/'
        if any(n.casefold().startswith(prefix.casefold()) for n in names):
            raise ValueError('成品已包含随包存档')
        for row in rows:
            folder = staged/row['id']
            for name in snapshot(folder):
                member = prefix + folder.name + '/' + name
                files[member] = digest(folder/name)
                z.write(folder/name, member)
    with zipfile.ZipFile(archive) as z:
        for member, expected in files.items():
            with z.open(member) as f:
                if hashlib.file_digest(f, 'sha256').digest() != expected:
                    raise ValueError('成品内存档校验失败')


if __name__ == '__main__':
    try:
        action, path, platform, _, *extra = sys.argv[1:]
        if action == 'scan':
            print(json.dumps(scan(Path(path)), ensure_ascii=False))
        elif action == 'stage':
            stage(Path(path), json.load(sys.stdin), Path(extra[0]))
        elif action == 'attach':
            attach(Path(path), platform, Path(extra[0]), json.load(sys.stdin))
        else:
            raise ValueError('无法识别的存档操作')
    except (OSError, ValueError, RuntimeError, expat.ExpatError, zipfile.BadZipFile) as error:
        sys.exit('存档检查未通过：' + str(error))
