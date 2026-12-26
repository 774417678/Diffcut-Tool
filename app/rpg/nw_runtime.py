"""Offline, content-addressed NW.js imports with per-game rollback receipts."""
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
from pathlib import Path
import hashlib
import json
import os
import re
import shutil
import stat
import sys
import tempfile

HERE = Path(__file__).resolve().parent
CACHE = Path(os.environ.get('DIFFCUT_RUNTIME') or HERE.parent / 'runtime')
MARKER = '.diffcut-nw'
RECEIPT = '.diffcut-nw.json'
CATALOG = json.loads((HERE / 'nwjs.json').read_text('ascii'))
# Only these canonical NW.js components may leave the game. Auxiliary tools,
# plugins, unknown DLLs, package.json, and game data never enter the library.
ROOT_NAMES = {n.lower() for v in CATALOG.values() for n in v['files'] if '/' not in n}
ROOT_NAMES.update(('natives_blob.bin', 'snapshot_blob.bin', 'nw.pak', 'icudt.dll'))
REQUIRED = {'nw.exe', 'nw.dll', 'nw_elf.dll', 'node.dll', 'ffmpeg.dll', 'icudtl.dat', 'resources.pak'}


def digest(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def regular(path):
    info = path.lstat()
    if stat.S_ISLNK(info.st_mode) or getattr(info, 'st_file_attributes', 0) & 1024:
        raise ValueError('不支持链接：' + str(path))
    if not (stat.S_ISREG(info.st_mode) or stat.S_ISDIR(info.st_mode)):
        raise ValueError('不是普通文件或目录：' + str(path))
    return stat.S_ISREG(info.st_mode)


def directory(path):
    if regular(path):
        raise ValueError('需要实际目录：' + str(path))


def allowed(name):
    if '/' not in name:
        return name.lower() in ROOT_NAMES
    return bool(re.fullmatch(r'(?:locales/[a-zA-Z0-9_-]+\.pak(?:\.info)?|swiftshader/lib(?:EGL|GLESv2)\.dll)', name, re.I))


def fingerprint(hashes):
    raw = json.dumps(hashes, sort_keys=True, separators=(',', ':')).encode('ascii')
    return 'nw-local-' + hashlib.sha256(raw).hexdigest()


def hashes_of(paths):
    def read(item):
        name, path = item
        if not regular(path):
            raise ValueError('运行组件不是普通文件：' + name)
        return name, digest(path)
    with ThreadPoolExecutor(4) as pool:
        return dict(pool.map(read, paths.items()))


def verify(folder, key):
    directory(folder.parent)
    directory(folder)
    paths = {}
    for path in folder.iterdir():
        if regular(path):
            if path.name.lower() == 'debug.log':  # Written by Chromium beside nw.exe.
                continue
            paths[path.name] = path
        elif path.name.lower() in ('locales', 'swiftshader'):
            for child in path.iterdir():
                paths[child.relative_to(folder).as_posix()] = child
        else:
            raise ValueError('运行库含未知目录：' + path.name)
    if not all(map(allowed, paths)):
        raise ValueError('运行库含未知文件：' + key)
    hashes = hashes_of(paths)
    if key in CATALOG:
        if hashes != CATALOG[key]['files']:
            raise ValueError('官方运行库内容已改变：' + key)
    elif fingerprint(hashes) != key:
        raise ValueError('本地运行库内容已改变：' + key)
    return hashes


def locate(key):
    return CACHE / key


def publish(key, sources):
    CACHE.mkdir(parents=True, exist_ok=True)
    directory(CACHE.parent)
    directory(CACHE)
    folder = CACHE / key
    if os.path.lexists(folder):
        verify(folder, key)
        return 0
    stage_tag = Path(os.environ.get('DIFFCUT_STAGE', '')).name
    scratch = CACHE / stage_tag if re.fullmatch(r'\.dt-[0-9a-f]{16}', stage_tag) else CACHE
    directory(scratch)
    with tempfile.TemporaryDirectory(dir=scratch, prefix='.nw-') as tmp:
        stage = Path(tmp) / key
        stage.mkdir()
        def copy(name):
            dst = stage / name
            dst.parent.mkdir(parents=True, exist_ok=True)
            shutil.copyfile(sources[name], dst)
        with ThreadPoolExecutor(4) as pool:
            list(pool.map(copy, sources))
        verify(stage, key)
        size = sum((stage / n).stat().st_size for n in sources)
        try:
            stage.rename(folder)
        except FileExistsError:
            verify(folder, key)
            return 0
        return size


def valid_exe(name):
    return (isinstance(name, str) and len(name) <= 240 and not name.startswith('.')
            and re.fullmatch(r'[^<>:"/\\|?*\x00-\x1f]+\.exe', name, re.I)
            and not re.fullmatch(r'(?:con|prn|aux|nul|com[0-9¹²³]|lpt[0-9¹²³])', name.split('.')[0].rstrip(), re.I))


def prepare(root, engine, exe, files):
    manifest = json.loads((root / 'package.json').read_text('utf-8-sig'))
    if not isinstance(manifest, dict) or manifest.get('main') != ('www/index.html' if engine == 'MV' else 'index.html'):
        raise ValueError('非标准 NW.js 入口')
    if (not valid_exe(exe) or exe.lower() in ('notification_helper.exe','chromedriver.exe','nwjc.exe','unins000.exe')
            or (root / 'package.nw').exists() or (root / (exe + '.manifest')).exists()):
        raise ValueError('非标准启动程序或内嵌包')
    if (root / '.diffcut-entry').exists() and (root / '.diffcut-entry').read_text('utf-8-sig').strip().lower() != exe.lower():
        raise ValueError('原启动入口记录冲突')
    sources = {}
    for path in files:
        rel = path.relative_to(root).as_posix()
        if rel.lower() == exe.lower():
            name = 'nw.exe'
        elif allowed(rel):
            name = rel
        else:
            continue
        if name in sources:
            raise ValueError('重复运行组件：' + name)
        sources[name] = path
    if not REQUIRED.issubset(sources) or sources['nw.exe'].name.lower() != exe.lower():
        raise ValueError('缺少标准 NW.js 组件')
    hashes = hashes_of(sources)
    # A content address is the local index. Old official folders remain usable;
    # missing credits may match an existing superset but never trigger a fetch.
    key = fingerprint(hashes)
    if not os.path.lexists(CACHE / key):
        for build, meta in CATALOG.items():
            expected = meta['files']
            if hashes == expected or (os.path.lexists(locate(build)) and
                    expected.keys() - hashes.keys() == {'credits.html'} and
                    all(expected.get(n) == h for n, h in hashes.items())):
                key = build
                break
    added = publish(key, sources)
    receipt = dict(schema=1, key=key, engine=engine, source=root.name, entry=exe,
                   created=datetime.now(timezone.utc).isoformat(),
                   action='import' if added else 'reuse',
                   files=[dict(original=p.relative_to(root).as_posix(), library=n,
                               bytes=p.stat().st_size, sha256=hashes[n]) for n,p in sorted(sources.items())])
    print(('新建本地公共库 ' if added else '复用本地公共库 ') + key, flush=True)
    return receipt, set(sources.values()), added


def read_receipt(root, key, hashes):
    path = root / RECEIPT
    if not regular(path) or path.stat().st_size > 1024 * 1024:
        raise ValueError('恢复清单无效')
    data = json.loads(path.read_text('utf8'))
    if data['schema'] != 1 or data['key'] != key or not valid_exe(data['entry']):
        raise ValueError('恢复清单入口或版本不匹配')
    seen = set()
    for row in data['files']:
        name = row['library']
        original = data['entry'] if name == 'nw.exe' else name
        if (name not in hashes or name in seen or row['sha256'] != hashes[name] or
                row['original'] != original or row['bytes'] != (locate(key) / name).stat().st_size):
            raise ValueError('恢复清单与运行库不匹配')
        seen.add(name)
    if not REQUIRED.issubset(seen) or hashes.keys() - seen not in (set(), {'credits.html'}):
        raise ValueError('恢复清单不完整')
    return data


def restore(root, data):
    # Publish only verified files. Existing user changes are never overwritten.
    # Marker removal is the commit point; a partial copy can safely resume.
    missing = []
    for row in data['files']:
        dst = root / row['original']
        if dst.parent != root and os.path.lexists(dst.parent):
            directory(dst.parent)
        if os.path.lexists(dst):
            if not regular(dst) or digest(dst) != row['sha256']:
                raise ValueError('已有文件与清单冲突，未覆盖：' + row['original'])
        else:
            missing.append(row)
    with tempfile.TemporaryDirectory(dir=root, prefix='.nw-restore-') as tmp:
        def copy(row):
            staged = Path(tmp) / row['original']
            staged.parent.mkdir(exist_ok=True)
            shutil.copyfile(locate(data['key']) / row['library'], staged)
            if digest(staged) != row['sha256']:
                raise ValueError('恢复校验失败：' + row['original'])
        with ThreadPoolExecutor(4) as pool:
            list(pool.map(copy, missing))
        for row in missing:
            dst = root / row['original']
            dst.parent.mkdir(exist_ok=True)
            directory(dst.parent)
            if os.path.lexists(dst):
                raise FileExistsError(dst)
            (Path(tmp) / row['original']).rename(dst)
    entry = root / '.diffcut-entry'
    if not os.path.lexists(entry):
        with entry.open('x', encoding='utf8') as stream:
            stream.write(data['entry'])
    elif not regular(entry) or entry.read_text('utf-8-sig').strip().lower() != data['entry'].lower():
        raise ValueError('原启动入口记录冲突，请检查 .diffcut-entry')
    (root / MARKER).unlink()
    print('已恢复本地运行库及原入口：' + data['entry'] + '，保留追溯清单和公共库。', flush=True)


def manage(root, key, rollback=False):
    directory(root)
    if not (key in CATALOG or re.fullmatch(r'nw-local-[a-f0-9]{64}', key)):
        raise ValueError('未知的公共运行库标识')
    marker = root / MARKER
    if not regular(marker) or marker.read_text('ascii').strip() != key:
        raise ValueError('游戏运行库标识已改变')
    folder = locate(key)
    if not folder.exists():
        raise ValueError('缺少本地公共库，请检查运行库路径或从备份恢复：' + str(folder))
    hashes = verify(folder, key)
    if not os.path.lexists(root / RECEIPT) and key in CATALOG and not rollback:
        return  # Legacy official build, no original filename receipt.
    data = read_receipt(root, key, hashes)
    if rollback:
        restore(root, data)
    else:
        print('公共运行库校验通过：' + key, flush=True)


if __name__ == '__main__':
    try:
        args = json.loads(sys.stdin.readline().lstrip('\ufeff'))
        manage(Path(args['root']), args['key'], args.get('rollback', False))
    except Exception as exc:
        print('运行库操作失败：' + str(exc), file=sys.stderr)
        sys.exit(1)
