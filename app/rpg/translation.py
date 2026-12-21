"""Install a local display-only dictionary in one selected library copy."""
import json
import os
from pathlib import Path
import re
import stat
import sys
import tempfile
import uuid

BRIDGE = Path(__file__).with_name('translation-bridge.js')
SCRIPT = 'cgt-translation.js'
TAG = f'<script src="js/{SCRIPT}"></script>'.encode('ascii')
# Preview copies already reference this script; keep their HTML and settings intact.
LEGACY = 'cgt-mtool.js'
OVERRIDE = 'diffcut-translation.json'
OFF = 'diffcut-translation.off'
CONTROLS = re.compile(r'\\(?:[a-z]+(?:\[[^\]\r\n]*\])?|[\s\S]?)|%\d+', re.I | re.ASCII)


def checked(path, directory=False):
    attrs = path.lstat()
    expected = stat.S_ISDIR if directory else stat.S_ISREG
    if not expected(attrs.st_mode) or getattr(attrs, 'st_file_attributes', 0) & 1024:
        raise ValueError('不支持链接或特殊文件：' + path.name)
    return attrs.st_size


def read(path, limit=32*1024*1024):
    if checked(path) > limit:
        raise ValueError('文件过大：' + path.name)
    with path.open('rb') as f:
        data = f.read(limit+1)
    if len(data) > limit:
        raise ValueError('文件过大：' + path.name)
    return data


def invalid_constant(value):
    raise ValueError('不是标准 JSON：' + value)


def dictionary(path):
    if path.suffix.lower() != '.json' or path.name.lower() in ('package.json', 'trans_progress.json', '.diffcut-nw.json'):
        raise ValueError('请选择译表 JSON，不支持进度文件或游戏配置。')
    data = read(path)
    table = json.loads(data.decode('utf-8-sig'), parse_constant=invalid_constant)
    if not isinstance(table, dict):
        raise ValueError('译表应为「原文 → 译文」的 JSON 对象。')
    usable = sum(1 for k, v in table.items() if isinstance(v, str) and k.strip() and v.strip() and k != v
                 and not re.search(r'[\x00-\x08\x0b-\x1f\ufffd]', v.replace('\r\n', '\n'))
                 and CONTROLS.findall(k) == CONTROLS.findall(v))
    if not usable:
        raise ValueError('没有可用译文，请检查译表内容和控制码。')
    return data, usable


def apply_changes(changes, root):
    # Keep previous user files; roll back even if Windows locks the final HTML.
    backup = root / '.diffcut-translation-backup' / uuid.uuid4().hex
    staged, originals, applied = {}, {}, []
    try:
        for path, data in changes.items():
            if os.path.lexists(path):
                original = read(path)
                if original == data:
                    continue
                backup.parent.mkdir(exist_ok=True)
                checked(backup.parent, True)
                backup.mkdir(exist_ok=True)
                saved = backup / path.name
                with saved.open('xb') as f:
                    f.write(original)
                originals[path] = saved
            if data is not None:
                with tempfile.NamedTemporaryFile(dir=path.parent, delete=False) as f:
                    staged[path] = Path(f.name)
                    f.write(data)
        for path in changes:
            if path in staged:
                if path in originals:
                    os.replace(staged[path], path)
                elif os.name == 'nt':
                    staged[path].rename(path)  # Windows fails if another file appeared.
                else:
                    os.link(staged[path], path)
            elif path in originals:
                path.unlink()
            else:
                continue
            applied.append(path)
    except Exception:
        for path in reversed(applied):
            if path in originals:
                os.replace(originals[path], path)
            else:
                path.unlink(missing_ok=True)
        raise
    finally:
        for temp in staged.values():
            temp.unlink(missing_ok=True)
    if originals:
        print('已备份旧文件：' + str(backup))


def manage(root, engine, action, source=None):
    root = Path(root)
    checked(root, True)
    if engine not in ('MV', 'MZ'):
        raise ValueError('仅支持 RPG Maker MV/MZ')
    core = 'rpg_core.js' if engine == 'MV' else 'rmmz_core.js'
    web = root
    if os.path.lexists(root/'www'):
        checked(root/'www', True)
        if (root/'www/js'/core).is_file():
            web = root/'www'
    js = web/'js'
    checked(js, True)
    checked(js/core)
    index, script, off = web/'index.html', js/SCRIPT, root/OFF
    html = read(index, 4*1024*1024)
    legacy_tag = f'<script src="js/{LEGACY}"></script>'.encode('ascii')
    if legacy_tag in html and TAG not in html:
        script = js/LEGACY
    installed = html.count(TAG) + html.count(legacy_tag) == 1 and script.is_file()
    changes = {}
    if action == 'import':
        data, count = dictionary(Path(source))
        if not installed:
            body = re.search(br'<body\b[^>]*>', html, re.I)
            if not body or any(n.encode() in html.lower() or os.path.lexists(js/n) for n in (SCRIPT, LEGACY)):
                raise ValueError('网页入口非标准或存在同名脚本，未更改。')
            anchor = body.end()
            delta = b'<script src="js/cgt-delta.js"></script>'
            if delta in html[anchor:]:
                anchor = html.index(delta, anchor) + len(delta)
            changes[script] = BRIDGE.read_bytes()
            changes[index] = html[:anchor] + b'\n' + TAG + b'\n' + html[anchor:]
        else:
            checked(script)
        changes[root/OVERRIDE] = data
        message = '已导入翻译，初筛可用 %d 条' % count
    elif action in ('enable', 'disable') and installed:
        checked(script)
        message = '已开启译表读取' if action == 'enable' else '已停用译表'
    else:
        raise ValueError('请先导入译表。')
    if action == 'disable':
        if not os.path.lexists(off):
            changes[off] = b''
    elif os.path.lexists(off):
        changes[off] = None
    apply_changes(changes, root)
    print(message + '，下次启动游戏生效。')


if __name__ == '__main__':
    try:
        manage(**json.loads(sys.stdin.readline().lstrip('\ufeff')))
    except Exception as exc:
        print('译表设置失败：' + str(exc), file=sys.stderr)
        sys.exit(1)
