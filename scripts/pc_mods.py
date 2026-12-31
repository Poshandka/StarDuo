"""Offline SMAPI inventory shared by both native builders. Never execute PC code."""
from __future__ import annotations

import hashlib
import json
import os
from pathlib import Path, PurePosixPath
import re
import shutil
import zlib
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
# Nexus 15792. Only the embedded, unedited example packs from ncarigon/StardewValleyMods
# 618be3d685c8793d3f0939fcdfa9f3687ebd6b31. Never ignore a directory by name alone.
EXAMPLE_PACKS = {
    ('ncarigon.bushbloommod', '1.3.1'): {
        'examples/[BBM] Bush Bloom Example': '394a920b02ff3bc41bbd1fb865a4789909ea592fac1919e4f47dd40bcc32cb6b',
        'examples/[CP] Advanced Bush Bloom Example': '8d208d232096efc1ce778e41fe5f64d87af4171e3eef1952fb84ca4cc5922d5d',
        'examples/[CP] Basic Bush Bloom Example': '19f174b1af0d269351d8e91028f3a47d256bd274f8c1f68f2d39776bbe37a3e1',
    },
}
# The assistants construct a fixed Nexus URL from a known numeric ID. Never open
# addresses or update keys supplied by a third-party manifest.
DEPENDENCY_PAGES = {
    'lumisteria.tilesheetsoutdoor': ('Lumisteria 室外贴图包', 10448),
    'lumisteria.lumitilesheetsindoor': ('Lumisteria 室内贴图包', 9599),
    'esca.farmtypemanager': ('农场类型管理器（FTM）', 3231),
    'pathoschild.contentpatcher': ('内容补丁框架（Content Patcher）', 1915),
    'spacechase0.spacecore': ('SpaceCore 框架', 1348),
    'spacechase0.genericmodconfigmenu': ('通用 Mod 配置菜单（GMCM）', 5098),
    'ncarigon.bushbloommod': ('灌木开花框架（Bush Bloom Mod）', 15792),
}
ID = re.compile(r'[A-Za-z0-9_.-]{1,200}')
# Allow SMAPI JSON comments and trailing commas without changing quoted text.
TOKENS = re.compile(r'"(?:[^"\\]|\\.)*"|//[^\r\n]*|/\*.*?\*/', re.S)
COMMAS = re.compile(r'"(?:[^"\\]|\\.)*"|,(?=\s*[}\]])')


def local_path(path):
    """Windows embedded Python may lack a longPathAware manifest."""
    path = Path(path)
    if os.name != 'nt':
        return path
    name = os.path.abspath(path)
    if name.startswith(('\\\\?\\', '\\\\.\\')):
        return Path(name)
    if name.startswith('\\\\'):
        return Path('\\\\?\\UNC\\' + name[2:])
    return Path('\\\\?\\' + name)


def check_path(path, folder=False):
    info = path.lstat()
    if getattr(info, 'st_file_attributes', 0) & 0x400 or not (
            stat.S_ISDIR(info.st_mode) if folder else stat.S_ISREG(info.st_mode)):
        raise ValueError('不读取链接或特殊文件：' + path.name)
    return info


def manifest_bytes(path):
    if file_size(path) > 1048576:
        raise ValueError('manifest.json 超过 1 MiB')
    raw = path.read_bytes()
    try:
        raw.decode('utf-8-sig')
        return raw
    except UnicodeDecodeError:
        pass
    # Some Chinese packs ship Windows-encoded metadata. Convert the private
    # manifest only, never rewrite PC files, settings, translations or assets.
    try:
        if raw.startswith((b'\xff\xfe', b'\xfe\xff')):
            return raw.decode('utf-16').encode('utf-8')
        text = raw.decode('gb18030')
        if re.search(r'[\u3400-\u9fff]', text) and text.encode('gb18030') == raw:
            return text.encode('utf-8')
    except (UnicodeError, LookupError):
        pass
    raise ValueError('无法识别清单编码，请将 manifest.json 另存为 UTF-8')


def read_manifest(path):
    raw = manifest_bytes(path)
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


def discover(folder, depth=0, archives=None):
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
                yield from discover(path, depth + 1, archives)
            elif archives is not None and path.suffix.lower() == '.zip':
                archives.append(path)
    except (OSError, ValueError) as exc:
        yield folder, None, str(exc)


def omitted(name, ftm):
    # FTM stores per-save JSON and content-pack save blobs under data/.
    return (name.lower().endswith(('_savedata.save', '.log', '.dmp')) or
            ftm and re.fullmatch(r'data/[^/]+_[0-9]+\.json', name, re.I))


class ZipMember:
    """A view valid only inside the open source zip. Never extract or execute PC files."""
    def __init__(self, archive, info):
        self.archive, self.info = archive, info

    def open(self, mode):
        return self.archive.open(self.info)

    def read_bytes(self):
        return self.archive.read(self.info)


def file_size(path):
    return path.info.file_size if isinstance(path, ZipMember) else check_path(path).st_size


def zip_packages(archive):
    # Work in the archive namespace, even on Windows. Split packs at manifest roots.
    members, roots, seen, directories = [], {}, {}, set()
    size = 0
    if len(archive.filelist) > 60000:
        raise ValueError('ZIP 条目过多，请拆分后重试')
    for info in archive.filelist:
        name = unicodedata.normalize('NFC', info.orig_filename.replace('\\', '/'))
        parts = name.removesuffix('/').split('/')
        kind = stat.S_IFMT(info.external_attr >> 16)
        if (len(parts) > 65 or any(not t or t.endswith(('.', ' ')) for t in parts)
                or ':' in name or any(ord(c) < 32 for c in name)
                or kind not in (0, stat.S_IFDIR, stat.S_IFREG) or info.external_attr & 0x400):
            raise ValueError('ZIP 含不安全路径、链接或特殊文件')
        if info.flag_bits & 1:
            raise ValueError('请先解密 ZIP')
        if any(t.startswith('.') or t.casefold() in IGNORE for t in parts):
            continue
        key = name.casefold().rstrip('/')
        if key in seen or key in directories and not name.endswith('/'):
            raise ValueError('ZIP 内有重名文件或大小写冲突')
        seen[key] = name.endswith('/')
        for parent in PurePosixPath(key).parents:
            if seen.get(str(parent)) is False:
                raise ValueError('ZIP 内的文件和目录冲突')
            directories.add(str(parent))
        if name.endswith('/'):
            continue
        size += info.file_size
        if info.file_size > 128 * 1024**2 or size > 2 * 1024**3:
            raise ValueError('超过单文件 128 MiB 或单包 2 GiB 限制')
        if parts[-1].casefold() == 'manifest.json':
            roots[tuple(parts[:-1])] = {}
        members.append((parts, ZipMember(archive, info)))
    if not roots:
        raise ValueError('ZIP 内没有 manifest.json，请使用原始 SMAPI Mod 包')
    # Keep nested manifests under the outermost package, just like discover().
    # package_files validates them before either selection or writing. A bad
    # package doesn't hide an unrelated sibling in a multi-Mod archive.
    for parts, member in members:
        for i in range(len(parts)):
            prefix = tuple(parts[:i])
            if prefix in roots:
                roots[prefix]['/'.join(parts[i:])] = member
                break
    return {'/'.join(prefix): files for prefix, files in roots.items() if files}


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
            if omitted(name, ftm):
                continue
            size += info.st_size
            if info.st_size > 128 * 1024**2 or size > 2 * 1024**3:
                raise ValueError('超过单文件 128 MiB 或单包 2 GiB 限制')
            yield file, name


def example_digest(files, prefix):
    """Fingerprint the whole example, including assets and any added files."""
    digest = hashlib.sha256()
    total = 0
    for name in sorted(files):
        file = files[name]
        total += file_size(file)
        if total > 1024 * 1024:
            return None
        data = file.read_bytes()
        if name.lower().endswith('.json'):
            data = data.removeprefix(b'\xef\xbb\xbf').replace(b'\r\n', b'\n')
        digest.update(name[len(prefix):].encode() + b'\0' + hashlib.sha256(data).digest())
    return digest.hexdigest()


def is_example_pack(files, prefix, parent, required, known):
    """Fail closed on ambiguous folders, real dependencies and edited known packs."""
    if len(prefix.split('/')) > 3 or prefix.split('/')[0].lower() not in ('example', 'examples'):
        return False
    manifests = [file for name, file in files.items() if name.lower().endswith('/manifest.json')]
    if len(manifests) != 1:
        return False
    child, _ = read_manifest(manifests[0])
    uid = child.get('uniqueid')
    if (not isinstance(uid, str) or not ID.fullmatch(uid) or uid.lower() in required
            or child.get('entrydll') or not child.get('contentpackfor')):
        return False
    if known is not None:
        expected = known.get(prefix[:-1])
        return bool(expected and example_digest(files, prefix) == expected)
    # An unknown author's example needs explicit evidence in both the pack
    # identity and the human-readable name, and must only contain content.
    title = child.get('name')
    provider, _, _ = dependency(child['contentpackfor'])
    if (provider.lower() not in (parent, 'pathoschild.contentpatcher')
            or not isinstance(title, str) or not re.search(r'\bexamples?\b|示例|範例|范例', title, re.I)
            or not re.search(r'(^|[._-])(?i:examples?)([._-]|$|[A-Z])', uid)
            or not child.get('version')):
        return False
    version(child['version'])
    names = {n[len(prefix):].lower() for n in files}
    return ('content.json' in names and not any(n.endswith('config.json') for n in names)
            and all(n.endswith(('.json', '.png', '.txt', '.md', '.tmx', '.tsx')) for n in names))


def package_files(row, folder, members=None):
    """Apply the same bounded file checks and exclusions to scans and staged copies."""
    uid = row['id'].lower()
    ftm = uid == 'esca.farmtypemanager'
    source = payload(folder, ftm=ftm) if members is None else (
        (file, name) for name, file in members.items() if not omitted(name, ftm))
    files, nested = {}, []
    for file, name in source:
        if len(files) >= 30000:
            raise ValueError('单个 Mod 超过 30,000 个文件')
        files[name] = file
        if name.lower().endswith('/manifest.json'):
            nested.append(name.rsplit('/', 1)[0])
    if not nested:
        return files
    if len(nested) > 32:
        raise ValueError('嵌套清单过多，请拆分 Mod 目录')
    main = next((f for n, f in files.items() if n.lower() == 'manifest.json'), None)
    if main is None:
        raise ValueError('主清单已变化，请重新扫描')
    manifest, digest = read_manifest(main)
    if digest != row['key']:
        raise ValueError('清单已变化，请重新扫描')
    required = {uid}
    for item in (manifest.get('dependencies') or []):
        name, _, needed = dependency(item)
        if needed:
            required.add(name.lower())
    if manifest.get('contentpackfor'):
        required.add(dependency(manifest['contentpackfor'])[0].lower())
    known = EXAMPLE_PACKS.get((uid, row['version']))
    if known is None and any(mod == uid for mod, _ in EXAMPLE_PACKS):
        known = {}  # Don't fall back to name matching on an unverified version.
    # A content pack may load files directly from its own example directory.
    # Keep it blocked if the entry file refers to that directory or is too
    # large to check. Ordinary Mods without nested manifests never pay this cost.
    if manifest.get('contentpackfor'):
        for name, file in files.items():
            if name.lower() == 'content.json' and (file_size(file) > 1024 * 1024 or
                    re.search(rb'examples?[/\\]', file.read_bytes(), re.I)):
                raise ValueError('内容包可能引用嵌套目录，不能自动排除，请核对原文件')
    for folder_name in nested:
        prefix = folder_name + '/'
        sample = {k: v for k, v in files.items() if k.startswith(prefix)}
        if not is_example_pack(sample, prefix, uid, required, known):
            raise ValueError('嵌套了另一份清单，无法确认是原装示例，请核对并拆分 · ' + folder_name)
        for name in sample:
            del files[name]
    row['examples'] = nested
    return files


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
    if not table or file_size(table) > 256 * 1024:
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


def inspect_mod(row, path, mobile, members=None):
    m, digest = read_manifest(path)
    for field in ('name', 'version', 'uniqueid'):
        if not isinstance(m.get(field), str) or not m[field].strip():
            raise ValueError('清单缺少 ' + field)
    uid = m['uniqueid']
    if (not ID.fullmatch(uid) or uid.startswith('.') or uid.endswith('.') or
            re.fullmatch('con|prn|aux|nul|com[1-9]|lpt[1-9]', uid.split('.')[0], re.I)):
        raise ValueError('UniqueID 不能用作安全文件名')
    row.update(name=m['name'], id=uid, version=m['version'], key=digest)
    installed = version(m['version'])
    # SMAPI 4.5.2 smapi-internal/metadata.json, TMXL Map Toolkit, AssumeBroken.
    if (SMAPI == '4.5.2' and uid.lower() == 'platonymous.tmxloader'
            and installed <= version('1.24.3-alpha.20240226')):
        raise ValueError('SMAPI 4.5.2 禁用此版 TMXL（Harmony 补丁失效）。请更新至高于 1.24.3-alpha.20240226 的兼容版，或停用依赖它的旧地图包')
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
    files = package_files(row, path.parent if members is None else None, members)
    row['config'] = any(n.lower() == 'config.json' for n in files)
    if entry:
        # A Windows install can have EntryDll and the actual filename in different
        # cases. Only rename a unique match in the private copy sent to the device.
        if entry not in files and all(ID.fullmatch(part) for part in entry.split('/')):
            found = [n for n in files if n.casefold() == entry.casefold()]
            if len(found) == 1:
                row['entryCase'] = [found[0], entry]
                files[entry] = files.pop(found[0])
        if entry not in files or not entry.lower().endswith('.dll'):
            raise ValueError('入口丢失或大小写不符：' + entry)
        if not managed_dll(files[entry]):
            raise ValueError('入口不是有效的 .NET 程序集')
    if uid.lower() in ('smapi.consolecommands', 'smapi.savebackup', 'smapi.errorhandler', 'starduo.companion'):
        row['skipped'] = True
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
    if row.get('examples'):
        row['note'] = f"已排除 {len(row['examples'])} 个示例 · " + row['note']


def scan(root, target, frameworks):
    root = local_path(root)
    try:
        root.lstat()
    except FileNotFoundError:
        return []
    pins = {FRAMEWORKS[k][0].lower(): FRAMEWORKS[k] for k in frameworks.split(',') if k and k != 'none'}
    by_id, rows = {}, []
    archives = []
    zip_hashes = {}

    def archive_digest(relative):
        if relative not in zip_hashes:
            path = root / relative
            check_path(path)
            with path.open('rb') as stream:
                zip_hashes[relative] = hashlib.file_digest(stream, 'sha256').digest()
        return zip_hashes[relative]

    def inspect(folder, manifest, error, prefix='', members=None):
        relative = folder.relative_to(root).as_posix()
        row = dict(name=folder.name, path=relative, version='', id='',
                   note='', config=False, key='', blocked=True, needs=[], _deps=[])
        if members is not None:
            row.update(archive=relative, prefix=prefix, path=relative + '/' + prefix)
        rows.append(row)
        try:
            if error or folder == root:
                raise ValueError(error or '不要将清单直接放在 Mods 根目录')
            inspect_mod(row, manifest, target == 'ipa', members)
            if members is not None:
                row['note'] = 'ZIP · ' + row['note']
            row['blocked'] = False
        except (OSError, ValueError, RecursionError, OverflowError, TypeError, RuntimeError,
                zipfile.BadZipFile, EOFError, zlib.error) as exc:
            row['note'] = str(exc)
        if row['id']:
            key = row['id'].lower()
            if row.get('skipped'):
                by_id.setdefault(key, row)
                return
            previous = by_id.get(key)
            if key in pins and not row['blocked']:
                row.update(blocked=True, skipped=True, note='已选内置前置。要保留电脑配置，请先取消对应的内置勾选')
            elif previous and members is not None and 'archive' not in previous:
                if not row['blocked']:
                    row.update(blocked=True, skipped=True, note='已安装同 ID 文件夹，优先使用解压版及其配置')
            elif previous:
                if (members is not None and not row['blocked'] and not previous['blocked']
                        and previous['prefix'] == prefix and previous['archive'] != relative
                        and archive_digest(previous['archive']) == archive_digest(relative)):
                    row.update(blocked=True, skipped=True, note='重复 ZIP，已保留 ' + previous['archive'])
                    return
                for item in (previous, row):
                    if not item['blocked']:
                        item.update(blocked=True, note='UniqueID 重复，请仅保留一个版本')
            else:
                by_id[key] = row

    for folder, manifest, error in discover(root, archives=archives):
        inspect(folder, manifest, error)
    for file in archives:
        try:
            check_path(file)
            with zipfile.ZipFile(file) as archive:
                for prefix, members in zip_packages(archive).items():
                    manifest = next(v for k, v in members.items() if k.lower() == 'manifest.json')
                    inspect(file, manifest, '', prefix, members)
        except (OSError, ValueError, RuntimeError, zipfile.BadZipFile, EOFError, zlib.error) as exc:
            inspect(file, None, '无法读取 ZIP，请检查或重新下载 · ' + str(exc))
    for row in rows:
        if not row['key'] or row['blocked']:
            row['key'] = '!' + row['path']

    def merge_missing(target, source):
        for key, (name, minimum) in source.items():
            if key not in target or minimum and version(minimum) > version(target[key][1] or '0'):
                target[key] = (name, minimum)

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
        needs, missing, errors = set(), {}, []
        for name, minimum, required in deps:
            if not required:
                continue
            key = name.lower()
            dep, pin = by_id.get(key), pins.get(key)
            if not pin and not dep:
                merge_missing(missing, {key: (name, minimum)})
                continue
            if pin:
                actual = pin[1]
            else:
                try:
                    resolve(dep, trail | {uid})
                except ValueError as exc:
                    dep.update(blocked=True, note=str(exc))
                if dep['blocked']:
                    merge_missing(missing, dep.get('missing', {}))
                    if not dep.get('retry'):
                        errors.append('前置不可用 ' + name + ' · ' + dep['note'][:170])
                    continue
                actual = dep['version']
                needs.update([dep['key'], *dep['needs']])
            if minimum and version(actual) < version(minimum):
                errors.append(f'{name} 需 ≥ {minimum}，已有 {actual}')
        if missing:
            row['missing'] = missing
            row['retry'] = not errors
            for key, (name, minimum) in missing.items():
                action = next(('，可勾选前置 ' + t for i, _, t in FRAMEWORKS.values() if i.lower() == key), '')
                errors.append('缺少 ' + name + (' ≥ ' + minimum if minimum else '') + action)
        if errors:
            row.update(blocked=True, note=' · '.join(errors))
            return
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
    return sorted(rows, key=lambda r: (r['blocked'], r.get('skipped', False), r['name'].casefold(), r['path']))


def assistance(rows):
    """Group actual missing IDs, never infer a cause from translated error text."""
    missing, manual, handled, skipped = {}, [], [], {}
    builtins = {uid.lower(): name for uid, _, name in FRAMEWORKS.values()}
    for row in rows:
        if row.get('skipped'):
            skipped.setdefault(row['note'], []).append(row['name'])
            continue
        if not row['blocked']:
            if row.get('examples'):
                handled.append(dict(kind='example', title=row['name'],
                                    detail=row['note'] + '\n' + '\n'.join(row['examples']), nexus=0))
            continue
        for key, (name, minimum) in row.get('missing', {}).items():
            item = missing.setdefault(key, dict(id=name, minimum=minimum, names=[]))
            if minimum and version(minimum) > version(item['minimum'] or '0'):
                item['minimum'] = minimum
            item['names'].append(row['name'])
        if not row.get('retry'):
            manual.append(dict(kind='error', title=row['name'], detail=row['note'] + '\n' + row['path'], nexus=0))
    dependencies = []
    for key, item in missing.items():
        label, nexus = DEPENDENCY_PAGES.get(key, (item['id'], 0))
        need = ' ≥ ' + item['minimum'] if item['minimum'] else ''
        hint = '可在主窗口勾选 ' + builtins[key] if key in builtins else '请将前置放入 Mods 后重新扫描'
        detail = (item['id'] + need + ' · ' + hint +
                  f"\n影响 {len(item['names'])} 项 · " + '、'.join(item['names']))
        dependencies.append(dict(kind='missing', title=label + need, detail=detail, nexus=nexus))
    for note, names in skipped.items():
        handled.append(dict(kind='skip', title=note, detail='、'.join(names), nexus=0))
    return dependencies + manual + handled


def stage(root, target, frameworks, selection, out):
    if not isinstance(selection, list) or not all(isinstance(s, str) for s in selection):
        raise ValueError('无效的 Mod 选择')
    if not selection:
        return
    root, out = local_path(root), local_path(out)
    rows = {r['key']: r for r in scan(root, target, frameworks)}
    chosen = set(selection)
    if any(k not in rows or rows[k]['blocked'] for k in chosen):
        raise ValueError('所选 Mod 已变化或不可用，请重新扫描并勾选')
    for key in chosen:
        r = rows[key]
        if not chosen.issuperset(r['needs']):
            raise ValueError(r['name'] + ' 缺少选中的前置，请重新勾选')
    out.mkdir(exist_ok=True)

    def selected_files():
        # Many packs share one download. Open that file only once during staging.
        grouped = {}
        for key in sorted(chosen):
            row = rows[key]
            if 'archive' not in row:
                yield row, package_files(row, root / row['path'])
            else:
                grouped.setdefault(row['archive'], []).append(row)
        for relative, packages in grouped.items():
            path = root / relative
            check_path(path)
            with zipfile.ZipFile(path) as archive:
                contents = zip_packages(archive)
                for row in packages:
                    files = contents.get(row['prefix'])
                    if not files:
                        raise ValueError('ZIP 已变化，请重新扫描')
                    yield row, package_files(row, None, files)

    for r, members in selected_files():
        # Keep each mod in its own archive. Existing 2.3.3+ installers import
        # only absent IDs, preserving the phone's catalog, configs and saves.
        archive = out / (r['id'] + '.zip')
        with zipfile.ZipFile(archive, 'x', zipfile.ZIP_DEFLATED, compresslevel=3, strict_timestamps=False) as z:
            for rel, path in members.items():
                if 'entryCase' in r and rel == r['entryCase'][0]:
                    rel = r['entryCase'][1]
                name = r['id'] + '/' + rel
                if rel.casefold() == 'manifest.json':
                    z.writestr(r['id'] + '/manifest.json', manifest_bytes(path))
                elif isinstance(path, ZipMember):
                    with path.open('rb') as src, z.open(name, 'w') as dest:
                        shutil.copyfileobj(src, dest, 256 * 1024)
                else:
                    z.write(path, name)
            if len(z.filelist) > 30000 or sum(i.file_size for i in z.filelist) > 2 * 1024**3:
                raise ValueError('Mod 太大，请重新扫描')
        # On Windows the writer retains native separators in ZipInfo.orig_filename.
        # Reopen the finished directory to verify the same paths the phone sees.
        with zipfile.ZipFile(archive) as z:
            manifests = [i for i in z.filelist if i.filename.rsplit('/', 1)[-1].lower() == 'manifest.json']
            if len(manifests) != 1 or hashlib.sha256(z.read(manifests[0])).hexdigest() != r['key']:
                raise ValueError('清单已变化，请重新扫描')


def attach(archive, target, staged, selection=None):
    """Append to a new *private* product before exclusive publication."""
    archive, staged = local_path(archive), local_path(staged)
    files = sorted(staged.glob('*.zip'))
    if not files:
        raise ValueError('没有可写入的 Mod')
    if selection is not None:
        actual = []
        for file in files:
            check_path(file)
            with zipfile.ZipFile(file) as mod:
                manifests = [n for n in mod.namelist() if n.casefold() == (file.stem + '/manifest.json').casefold()]
                if len(manifests) != 1:
                    raise ValueError('随包 Mod 清单不完整，已停止生成')
                raw = mod.read(manifests[0])
                actual.append(hashlib.sha256(raw).hexdigest())
        if not isinstance(selection, list) or sorted(actual) != sorted(selection):
            raise ValueError('待写入的 Mod 与勾选项不符，请重新扫描')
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
        if action == 'inventory':
            rows = scan(Path(path), platform, keys)
            print(json.dumps(dict(mods=rows, issues=assistance(rows)), ensure_ascii=False))
        elif action == 'scan':
            print(json.dumps(scan(Path(path), platform, keys), ensure_ascii=False))
        elif action == 'stage':
            stage(Path(path), platform, keys, json.load(sys.stdin), Path(extra[0]))
        elif action == 'attach':
            selection = json.load(sys.stdin) if extra[1:] == ['--verify-selected'] else None
            attach(Path(path), platform, Path(extra[0]), selection)
        else:
            raise ValueError('无法识别的任务')
    except (ValueError, OSError, KeyError, RuntimeError, zipfile.BadZipFile, EOFError, zlib.error) as error:
        sys.exit('Mod 检查未通过：' + str(error))
