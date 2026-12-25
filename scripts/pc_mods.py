"""Offline SMAPI inventory shared by both native builders. Never execute PC code."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path
import re
import stat
import struct
import sys
import unicodedata
import zipfile

# Keep in sync with the three optional archives shipped by LocalFrameworks.
FRAMEWORKS = {
    'cp': ('Pathoschild.ContentPatcher', '2.9.1', 'Content Patcher'),
    'spacecore': ('spacechase0.SpaceCore', '1.28.4', 'SpaceCore'),
    'gmcm': ('spacechase0.GenericModConfigMenu', '1.16.0', 'GMCM'),
}
SMAPI = '4.5.2'
GAME = '1.6.15.24356'
SVE = ('FlashShifter.StardewValleyExpandedCP', 'FlashShifter.SVECode', 'FlashShifter.SVE-FTM')
RSV = ('Rafseazz.RSVCP', 'Rafseazz.RidgesideVillage', 'Rafseazz.RSVCC', 'Rafseazz.RSVFTM')
IGNORE = {'__macosx', 'saves', 'save-backups', 'errorlogs', 'logs', 'crashdumps', 'smapi-internal'}
ID = re.compile(r'[A-Za-z0-9_.-]{1,200}')
# Allow SMAPI JSON comments and trailing commas without changing quoted text.
TOKENS = re.compile(r'"(?:[^"\\]|\\.)*"|//[^\r\n]*|/\*.*?\*/', re.S)
COMMAS = re.compile(r'"(?:[^"\\]|\\.)*"|,(?=\s*[}\]])')


def check_path(path, folder=False):
    info = path.lstat()
    if getattr(info, 'st_file_attributes', 0) & 0x400 or not (
            stat.S_ISDIR(info.st_mode) if folder else stat.S_ISREG(info.st_mode)):
        raise ValueError('不读取链接或特殊文件：' + path.name)
    return info


def read_manifest(path):
    if check_path(path).st_size > 1048576:
        raise ValueError('manifest.json 超过 1 MiB')
    raw = path.read_bytes()
    text = TOKENS.sub(lambda m: m[0] if m[0][0] == '"' else ' ', raw.decode('utf-8-sig'))
    text = COMMAS.sub(lambda m: m[0] if m[0][0] == '"' else '', text)
    data = json.loads(text)
    if not isinstance(data, dict):
        raise ValueError('清单需要是 JSON 对象')
    return {k.lower(): v for k, v in data.items()}, hashlib.sha256(raw).hexdigest()


def version(v):
    parts = re.fullmatch(r'(\d+(?:\.\d+){0,3})(?:-([^+]+))?(?:\+.*)?', str(v).strip())
    if not parts:
        raise ValueError('无法识别版本 ' + str(v)[:60])
    numbers = tuple(map(int, parts[1].split('.')))
    pre = tuple((0, int(t)) if t.isdigit() else (1, t.lower()) for t in (parts[2] or '').split('.'))
    return numbers + (0,) * (4 - len(numbers)), parts[2] is None, pre


def dependency(dep):
    if not isinstance(dep, dict):
        raise ValueError('依赖项格式无效')
    dep = {k.lower(): v for k, v in dep.items()}
    key = dep.get('uniqueid')
    if not isinstance(key, str) or not ID.fullmatch(key) or not isinstance(dep.get('isrequired', True), bool):
        raise ValueError('依赖项标识或 IsRequired 无效')
    minimum = dep.get('minimumversion')
    if minimum is not None and not isinstance(minimum, str):
        raise ValueError('依赖 MinimumVersion 格式无效')
    if minimum:
        version(minimum)
    return key, minimum, dep.get('isrequired', True)


def managed_dll(path):
    # The CLR header is a necessary condition only. Do not load user DLLs.
    with path.open('rb') as src:
        if src.read(2) != b'MZ':
            return False
        src.seek(60)
        offset = int.from_bytes(src.read(4), 'little')
        src.seek(offset)
        header = src.read(26)
        if len(header) != 26 or header[:4] != b'PE\0\0':
            return False
        size = {0x10b: 96, 0x20b: 112}.get(int.from_bytes(header[24:], 'little'))
        if not size or int.from_bytes(header[20:22], 'little') < size + 120:
            return False
        src.seek(offset + 24 + size + 112)
        entry = src.read(8)
        return len(entry) == 8 and all(struct.unpack('<II', entry))


def children(folder):
    check_path(folder, True)
    return sorted((p for p in folder.iterdir() if not p.name.startswith('.') and
                   p.name.lower() not in IGNORE), key=lambda p: p.name.casefold())


def discover(folder, depth=0):
    try:
        if depth > 40:
            raise ValueError('目录嵌套过深')
        paths = children(folder)
        manifests = [p for p in paths if p.name.lower() == 'manifest.json']
        if manifests:
            if len(manifests) > 1:
                raise ValueError('重复的 manifest.json')
            yield folder, manifests[0], ''
            return
        for path in paths:
            if path.is_symlink() or path.is_dir() or getattr(path.lstat(), 'st_file_attributes', 0) & 0x400:
                yield from discover(path, depth + 1)
    except (OSError, ValueError) as exc:
        yield folder, None, str(exc)


def payload(folder, *, ftm=False):
    # Match ModLibrary's per-archive limits and canonical path rules.
    todo, size, paths = [folder], 0, set()
    while todo:
        parent = todo.pop()
        for file in children(parent):
            rel = file.relative_to(folder)
            name = unicodedata.normalize('NFC', rel.as_posix())
            if (len(rel.parts) > 64 or any(ch in name for ch in ':\\') or
                    any(ord(c) < 32 for c in name) or any(p.endswith(('.', ' ')) for p in rel.parts)):
                raise ValueError('不支持的文件名：' + name)
            if name.casefold() in paths:
                raise ValueError('文件名大小写冲突：' + name)
            paths.add(name.casefold())
            if file.is_dir():
                check_path(file, True)
                todo.append(file)
                continue
            info = check_path(file)
            # FTM writes save-specific JSON next to data/default.json, and
            # also writes save blobs in *content packs* under their data/.
            if name.lower().endswith('_savedata.save') or (
                    ftm and re.fullmatch(r'data/[^/]+_[0-9]+\.json', name, re.I)):
                continue
            if file.suffix.lower() in {'.log', '.dmp'}:
                continue
            if file.name.lower() == 'manifest.json' and parent != folder:
                raise ValueError('嵌套了另一份清单，请拆分 Mod 目录')
            size += info.st_size
            if info.st_size > 128 * 1024**2 or size > 2 * 1024**3:
                raise ValueError('超过单文件 128 MiB 或单包 2 GiB 限制')
            yield file, name


def legacy_kit():
    # Don't advertise the new in-memory 8.0 patch to an older offline runtime.
    base = Path(__file__).resolve().parent
    if base.name == 'tools' and (base.parent/'VERSION').is_file():
        return version((base.parent/'VERSION').read_text().strip()) < version('2.3.4')
    if (base/'Source.zip').is_file():
        with zipfile.ZipFile(base/'Source.zip') as z:
            return version(z.read('VERSION').decode().strip()) < version('2.3.4')
    return False


def missing_rsv_audio(files):
    paths = {k.casefold(): v for k, v in files.items()}
    table = paths.get('data/music.json')
    if not table or table.stat().st_size > 256 * 1024:
        return 0
    data, _ = read_manifest(table)
    missing = set()
    for change in data.get('changes') or []:
        if not (isinstance(change, dict) and change.get('Action') == 'EditData' and
                change.get('Target') == 'Data/AudioChanges' and 'When' not in change and
                'Enabled' not in change and isinstance(change.get('Entries'), dict)):
            continue
        for cue in change['Entries'].values():
            if not isinstance(cue, dict) or not isinstance(cue.get('FilePaths'), list):
                continue
            for audio in cue['FilePaths']:
                match = re.fullmatch(r'{{AbsoluteFilePath: (Assets/Music/[^{}:/\\*?]+)}}', str(audio), re.I)
                if match and match[1].casefold() not in paths:
                    missing.add(match[1].casefold())
    return len(missing)


def inspect_mod(row, path, mobile):
    m, digest = read_manifest(path)
    for field in ('name', 'version', 'uniqueid'):
        if not isinstance(m.get(field), str) or not m[field].strip():
            raise ValueError('清单缺少 ' + field)
    uid = m['uniqueid']
    if (not ID.fullmatch(uid) or uid.startswith('.') or uid.endswith('.') or
            re.fullmatch('con|prn|aux|nul|com[1-9]|lpt[1-9]', uid.split('.')[0], re.I)):
        raise ValueError('UniqueID 不能用作安全文件名')
    row.update(name=m['name'], id=uid, version=m['version'], key=digest)
    version(m['version'])
    for k, name, actual in [('minimumapiversion', 'SMAPI', SMAPI), ('minimumgameversion', '游戏', GAME)]:
        if m.get(k) and version(m[k]) > version(actual):
            raise ValueError(f'需要 {name} {m[k]}，当前 {actual}')
    dll, pack = m.get('entrydll'), m.get('contentpackfor')
    if bool(dll) == bool(pack):
        raise ValueError('应指定 EntryDll 或 ContentPackFor 其中一项')
    deps = m.get('dependencies')
    if deps is not None and not isinstance(deps, list):
        raise ValueError('Dependencies 应为列表')
    row['_deps'] = [dependency(d) for d in deps or []]
    if pack:
        provider, minimum, _ = dependency(pack)
        row['_deps'].append((provider, minimum, True))
    if dll is not None and (not isinstance(dll, str) or not dll.strip()):
        raise ValueError('EntryDll 应为文件名')
    entry = dll.replace('\\', '/') if dll else None
    files = {}
    for file, name in payload(path.parent, ftm=uid.lower() == 'esca.farmtypemanager'):
        if len(files) >= 30000:
            raise ValueError('单个 Mod 超过 30,000 个文件')
        files[name] = file
    row['config'] = any(n.lower() == 'config.json' for n in files)
    if entry:
        if entry not in files or not entry.lower().endswith('.dll'):
            raise ValueError('入口丢失或大小写不符：' + entry)
        if not managed_dll(files[entry]):
            raise ValueError('入口不是有效的 .NET 程序集')
    if uid.lower() in ('smapi.consolecommands', 'smapi.savebackup', 'smapi.errorhandler', 'starduo.companion'):
        raise ValueError('系统组件，不从电脑迁移')
    if mobile and uid.lower() == 'peacefulend.alternativetextures' and m['version'] == '8.0.0' and legacy_kit():
        raise ValueError('本版 iOS 模板不支持 8.0.0 绘制补丁，请改用 Alternative Textures 8.1.1')
    if pack and provider.lower() == 'pathoschild.contentpatcher' and 'content.json' not in {n.lower() for n in files}:
        raise ValueError('Content Patcher 内容包缺少 content.json，请安装完整包')
    if uid.lower() == 'flashshifter.sve-ftm' and (not pack or provider.lower() != 'esca.farmtypemanager'):
        raise ValueError('SVE-FTM 缺少 Esca.FarmTypeManager 声明，请更新完整包')
    row['note'] = '代码 Mod · 需进游戏确认' if entry else '内容包 · 清单通过'
    if uid.lower() == 'rafseazz.rsvcp':
        missing = missing_rsv_audio(files)
        if missing:
            row['note'] = f'缺少 {missing} 个音乐文件 · 请补齐里奇赛德村主包'
    if mobile and uid.lower() == 'flashshifter.svecode' and m['version'] == '1.15.10':
        row['note'] = '旧版可能初始化失败 · 建议整套更新到 1.15.11'
    if mobile and uid.lower() == 'rafseazz.ridgesidevillage' and m['version'] == '2.5.17':
        row['note'] = '需同版主包、SpaceCore、Custom Companions 和 Farm Type Manager'
    if mobile and any(n.lower().endswith(('.so', '.dylib', '.exe')) for n in files):
        row['note'] = '含桌面原生组件，iOS 可能无法运行'


def scan(root, target, frameworks):
    root = Path(root)
    try:
        root.lstat()
    except FileNotFoundError:
        return []
    pins = {FRAMEWORKS[k][0].lower(): FRAMEWORKS[k] for k in frameworks.split(',') if k and k != 'none'}
    by_id, rows = {}, []
    for folder, manifest, error in discover(root):
        row = dict(name=folder.name, path=folder.relative_to(root).as_posix(), version='', id='',
                   note='', config=False, key='', blocked=True, needs=[], _deps=[])
        rows.append(row)
        try:
            if error or folder == root:
                raise ValueError(error or '不要将清单直接放在 Mods 根目录')
            inspect_mod(row, manifest, target == 'ipa')
            row['blocked'] = False
        except (OSError, ValueError, RecursionError, OverflowError, TypeError) as exc:
            row['note'] = str(exc)
        if row['id']:
            key = row['id'].lower()
            if key in by_id:
                for item in (by_id[key], row):
                    item.update(blocked=True, note='UniqueID 重复，请仅保留一个版本')
            else:
                by_id[key] = row
            if key in pins:
                row.update(blocked=True, note='已选内置前置。要保留电脑配置，请先取消对应的内置勾选')
        if not row['key'] or row['blocked']:
            row['key'] = '!' + row['path']

    def resolve(row, trail):
        if row.get('_done') or row['blocked']:
            return
        uid = row['id'].lower()
        if uid in trail:
            raise ValueError('循环依赖：' + row['id'])
        if len(trail) > 100:
            raise ValueError('依赖层级过多')
        # These expansions are distributed as a set. Their code and support
        # packs can declare only one side of that relationship in manifest.json.
        deps = list(row['_deps'])
        for group in (SVE, RSV):
            if uid in [k.lower() for k in group]:
                main = by_id.get(group[0].lower())
                if uid != group[0].lower() and not main:
                    raise ValueError('需要完整主包 ' + group[0])
                if uid == group[0].lower():
                    deps += [(k, None, True) for k in group[1:]]
                    if group == RSV and by_id.get(group[1].lower(), {}).get('version', row['version']) != row['version']:
                        raise ValueError('里奇赛德村主包与代码版本不一致，请使用同一整包')
                    if group == RSV and row['version'] in ('2.5.17', '2.5.18'):
                        support = ('2.5.17', row['version'])
                        if any(by_id.get(k.lower(), {}).get('version', row['version']) not in support for k in group[2:]):
                            raise ValueError('里奇赛德村 CC 或 FTM 与主包版本不匹配，请使用同一整包')
                    if group == SVE and any(by_id.get(k.lower(), {}).get('version', row['version']) != row['version']
                                            for k in group[1:]):
                        raise ValueError('SVE 三个组件版本不一致，请整套更新到 1.15.11')
        needs = set()
        for name, minimum, required in deps:
            if not required:
                continue
            key = name.lower()
            dep, pin = by_id.get(key), pins.get(key)
            if not pin and not dep:
                action = next(('，可勾选前置 ' + t for i, _, t in FRAMEWORKS.values() if i.lower() == key), '')
                raise ValueError('缺少 ' + name + (' ≥ ' + minimum if minimum else '') + action)
            if pin:
                actual = pin[1]
            else:
                resolve(dep, trail | {uid})
                if dep['blocked']:
                    raise ValueError('前置不可用 ' + name + ' · ' + dep['note'][:170])
                actual = dep['version']
                needs.update([dep['key'], *dep['needs']])
            if minimum and version(actual) < version(minimum):
                raise ValueError(f'{name} 需 ≥ {minimum}，已有 {actual}')
        row.update(needs=sorted(needs), _done=True)

    for row in rows:
        try:
            resolve(row, set())
        except ValueError as exc:
            row.update(blocked=True, note=str(exc))
    for group in (SVE, RSV):
        members = [by_id[k.lower()] for k in group if k.lower() in by_id]
        if not members:
            continue
        bad = next((r for r in members if r['blocked']), None)
        required = {k for r in members for k in [r['key'], *r['needs']]}
        for row in members:
            if bad and not row['blocked']:
                row.update(blocked=True, note='请补齐整套扩展 · ' + bad['note'])
            elif not bad:
                row['needs'] = sorted(required - {row['key']})
    # Propagate any group-level failure and include the full dependency closure.
    index = {r['key']: r for r in rows}
    for row in rows:
        if not row['blocked']:
            pending, all_keys = list(row['needs']), set()
            while pending:
                key = pending.pop()
                if key not in all_keys:
                    all_keys.add(key)
                    pending.extend(index[key]['needs'])
            if any(index[k]['blocked'] for k in all_keys):
                row.update(blocked=True, note='需要完整可用的扩展和配套前置')
            row['needs'] = sorted(all_keys - {row['key']})
        row.pop('_deps')
        row.pop('_done', None)
    return sorted(rows, key=lambda r: (r['blocked'], r['name'].casefold(), r['path']))


def stage(root, target, frameworks, selection, out):
    if not isinstance(selection, list) or not all(isinstance(s, str) for s in selection):
        raise ValueError('无效的 Mod 选择')
    if not selection:
        return
    rows = {r['key']: r for r in scan(root, target, frameworks)}
    chosen = set(selection)
    if any(k not in rows or rows[k]['blocked'] for k in chosen):
        raise ValueError('所选 Mod 已变化或不可用，请重新扫描并勾选')
    for key in chosen:
        r = rows[key]
        if not chosen.issuperset(r['needs']):
            raise ValueError(r['name'] + ' 缺少选中的前置，请重新勾选')
    out.mkdir(exist_ok=True)
    for key in sorted(chosen):
        r = rows[key]
        folder = root / r['path']
        # Keep each mod in its own archive. Existing 2.3.3+ installers import
        # only absent IDs, preserving the phone's catalog, configs and saves.
        archive = out / (r['id'] + '.zip')
        with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=3, strict_timestamps=False) as z:
            for path, rel in payload(folder, ftm=r['id'].lower() == 'esca.farmtypemanager'):
                z.write(path, r['id'] + '/' + rel)
            if len(z.filelist) > 30000 or sum(i.file_size for i in z.filelist) > 2 * 1024**3:
                raise ValueError('Mod 太大，请重新扫描')
        # On Windows the writer retains native separators in ZipInfo.orig_filename.
        # Reopen the finished directory to verify the same paths the phone sees.
        with zipfile.ZipFile(archive) as z:
            manifests = [i for i in z.filelist if i.filename.rsplit('/', 1)[-1].lower() == 'manifest.json']
            if len(manifests) != 1 or hashlib.sha256(z.read(manifests[0])).hexdigest() != key:
                raise ValueError('清单已变化，请重新扫描')


def attach(archive, target, staged):
    """Append to a new *private* product before exclusive publication."""
    files = sorted(staged.glob('*.zip'))
    if not files:
        raise ValueError('没有可写入的 Mod')
    with zipfile.ZipFile(archive, 'a') as z:
        names = {n.casefold() for n in z.namelist()}
        bases = [n[:-len('Info.plist')] for n in z.namelist() if re.fullmatch(r'Payload/[^/]+\.app/Info\.plist', n)]
        if target == 'ipa' and len(bases) != 1 or target == 'windows' and 'stardew/stardew.exe' not in names:
            raise ValueError('成品目录不符合预期')
        prefix = (bases[0] if target == 'ipa' else 'Stardew/') + 'FrameworkMods/'
        for file in files:
            key = prefix + file.name
            if key.casefold() in names:
                raise ValueError('重复的随包 Mod：' + file.name)
            z.write(file, key)
    with zipfile.ZipFile(archive) as z:
        for file in files:
            with z.open(prefix + file.name) as source, file.open('rb') as expected:
                if hashlib.file_digest(source, 'sha256').digest() != hashlib.file_digest(expected, 'sha256').digest():
                    raise ValueError('写入 Mod 后校验失败：' + file.name)


if __name__ == '__main__':
    try:
        action, path, platform, keys, *extra = sys.argv[1:]
        if action == 'scan':
            print(json.dumps(scan(Path(path), platform, keys), ensure_ascii=False))
        elif action == 'stage':
            stage(Path(path), platform, keys, json.load(sys.stdin), Path(extra[0]))
        elif action == 'attach':
            attach(Path(path), platform, Path(extra[0]))
        else:
            raise ValueError('无法识别的任务')
    except (ValueError, OSError, KeyError, RuntimeError, zipfile.BadZipFile) as error:
        sys.exit('Mod 检查未通过：' + str(error))
