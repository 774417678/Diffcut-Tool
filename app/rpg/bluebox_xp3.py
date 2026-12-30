"""Bridge to the DCTool-minimal BlueBox XP3 core for protected/encrypted XP3.

Only used after the strict local XP3 reader rejects an archive as protected or
non-standard. The bundled CLI (built from the pruned bluebox-src) performs XP3
decryption and payload verification; this module stages the archive, verifies
every exported entry's SHA-256, and writes a clean destination directory.
"""
from pathlib import Path
import hashlib
import json
import os
import re
import shutil
import stat
import subprocess
import tempfile

HERE = Path(__file__).resolve().parent
BLUEBOX = HERE.parent / 'bluebox'
CLI = BLUEBOX / 'dctool-bluebox.exe'
TIMEOUT = 3600


def available():
    return CLI.is_file()


def _regular(path):
    info = path.lstat()
    return stat.S_ISREG(info.st_mode) and not (getattr(info, 'st_file_attributes', 0) & 1024)


def _run(args, timeout=TIMEOUT):
    if not available():
        raise ValueError('未部署蓝匣核心组件（Windows/bluebox/dctool-bluebox.exe）')
    command = [str(CLI), *map(str, args)]
    try:
        process = subprocess.run(command, cwd=str(BLUEBOX), stdin=subprocess.DEVNULL,
                                 capture_output=True, timeout=timeout,
                                 creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
    except subprocess.TimeoutExpired:
        raise ValueError('蓝匣组件处理超时') from None
    except OSError as error:
        raise ValueError('无法启动蓝匣组件：' + str(error)) from None
    text = process.stdout.decode('utf-8', 'replace').strip()
    payload = None
    for line in reversed(text.splitlines()):
        line = line.strip()
        if not line.startswith('{'):
            continue
        try:
            payload = json.loads(line)
            break
        except json.JSONDecodeError:
            continue
    if not isinstance(payload, dict):
        detail = process.stderr.decode('utf-8', 'replace').strip()
        raise ValueError('蓝匣组件未返回结果（返回码 %d）%s' %
                         (process.returncode, ('：' + detail) if detail else ''))
    return process.returncode, payload


def _message(envelope):
    error = envelope.get('error')
    if isinstance(error, dict):
        message = error.get('message') or error.get('type') or ''
        guide = envelope.get('guide')
        return str(message) + (('（' + str(guide) + '）') if guide else '')
    return ''


def probe(path, origin=0):
    """Cheap single-file probe: does the BlueBox XP3 core see a readable directory?"""
    path = Path(path)
    try:
        _, envelope = _run(['probe', str(path), str(int(origin or 0))], timeout=120)
    except Exception as error:
        return dict(readable=False, error=str(error))
    if not envelope.get('ok'):
        return dict(readable=False, error=_message(envelope) or '蓝匣无法识别该文件')
    data = envelope.get('data') or {}
    protection = data.get('protection') if isinstance(data.get('protection'), dict) else {}
    readable = bool(data.get('directoryReadable'))
    return dict(readable=readable,
                kind=str(data.get('kind') or 'xp3'),
                protected=int(data.get('protectedEntries') or protection.get('protectedEntries') or 0),
                directoryReadable=readable,
                status=str(data.get('status') or protection.get('status') or ''),
                verifiedProfile=str(data.get('verifiedProfile') or protection.get('verifiedProfile') or ''),
                warning=str(data.get('warning') or ''),
                error='' if readable else '蓝匣未能读取该封包目录')


def _stage(path, destination_parent):
    """Put a hardlink (or copy) of the archive in a temporary directory."""
    path = Path(path)
    candidates = [Path(destination_parent), path.parent, Path(tempfile.gettempdir())]
    seen = set()
    for parent in candidates:
        try:
            parent = parent.resolve()
        except OSError:
            continue
        if parent in seen or not parent.is_dir():
            continue
        seen.add(parent)
        try:
            root = Path(tempfile.mkdtemp(prefix='.dt-bb-', dir=parent))
        except OSError:
            continue
        target = root / path.name
        try:
            os.link(path, target)
            return root, target
        except OSError:
            pass
        # Never copy into the source game directory; only the destination or
        # system temporary directory may receive a full copy.
        if parent == path.parent.resolve():
            _cleanup(root)
            continue
        try:
            shutil.copyfile(path, target)
            return root, target
        except OSError:
            _cleanup(root)
            continue
    raise ValueError('无法为蓝匣组件准备临时输入')


def _cleanup(root):
    shutil.rmtree(root, ignore_errors=True)


def _diagnose(archive, origin=0):
    """Read the route/status when extraction produced nothing."""
    try:
        _, envelope = _run(['probe', str(archive), str(int(origin or 0))], timeout=120)
    except Exception:
        return ''
    data = envelope.get('data') if envelope.get('ok') else None
    if not isinstance(data, dict):
        return ''
    parts = []
    status = data.get('status')
    if status:
        parts.append('阶段=' + str(status))
    profile = data.get('verifiedProfile')
    if profile:
        parts.append('配置=' + str(profile))
    elif status:
        parts.append('家族=XP3')
    if data.get('directoryEntries') is not None:
        parts.append('目录 %s 项，受保护 %s 项' %
                     (data.get('directoryEntries'), data.get('protectedEntries', 0)))
    warning = data.get('warning')
    if warning:
        parts.append('证据=' + str(warning)[:240])
    return '；'.join(parts)


class IncompleteArchive(ValueError):
    """No published output and no permission to repack."""


def _require(condition, detail):
    if not condition:
        raise IncompleteArchive('XP3 提取不完整，保留原包：' + detail)


def _check_receipt(stats, data, entries):
    expected = stats['files']
    protected = stats['protected']
    warnings = data.get('warnings')
    _require(isinstance(warnings, list) and all(isinstance(w, str) for w in warnings),
             '缺少有效诊断')
    # Use source File records, not the backend directory (it can silently shrink).
    candidate = stats.get('notice_candidate')
    prefix = stats['archive'] + '：'
    notice = any(
        (candidate == 'explicit' and w.startswith(prefix + '跳过 1 个无效或无法映射的条目（XP3 分段总长度不符：$$$ This is a protected archive. $$$ ')) or
        (candidate == 'indexed' and w.startswith(prefix + '识别到 1 个归档提示占位；'))
        for w in warnings)
    if notice and expected == protected + 1:
        expected -= 1
    _require(data.get('outcome') == 'completed' and data.get('rejected') == [],
             '后端部分成功或存在拒绝项')
    _require(type(data.get('files')) is int and data['files'] == len(entries) == expected > 0,
             '实际 %d 项，索引应有 %d 项，其中受保护 %d 项' % (len(entries),expected,protected))
    if protected:
        proof = data.get('protection') or {}
        _require(isinstance(proof, dict) and proof.get('protectedEntries') == protected
                 and not proof.get('unverifiedByExtension')
                 and (proof.get('status') == 'profile-verified' or
                      any('已通过独立条目校验' in w for w in warnings)),
                 '无完整的受保护条目校验记录')
    return expected


def _tree_id(items):
    h = hashlib.sha256()
    for row in sorted(items):
        h.update(json.dumps(row, ensure_ascii=True, separators=(',',':')).encode('ascii') + b'\n')
    return h.hexdigest()


def verify_for_repack(stats, receipt, entries):
    """Re-read private tree; never trust a success boolean or a raw count alone."""
    _require(isinstance(receipt, dict) and receipt.get('ok') is True
             and receipt.get('complete') is True and receipt.get('archive') == stats['archive'],
             '缺少完整提取回执')
    skipped = receipt.get('notices')
    _require(type(skipped) is int and (skipped == 0 or
             (skipped == 1 and stats.get('notice_candidate') in ('explicit','indexed')
              and stats['files']==stats['protected']+1)), '归档提示数不符')
    _require(len(entries) > 0 and len(entries) == stats['files'] - skipped ==
             receipt.get('expected') == receipt.get('files'), '落盘数量与原索引不符')
    def rows():
        for name, file in entries:
            _require(_regular(file), '非普通文件')
            with file.open('rb') as f:
                yield name, file.stat().st_size, hashlib.file_digest(f, 'sha256').hexdigest()
    _require(_tree_id(rows()) == receipt.get('manifest_sha256'), '回封前清单或摘要不符')


def _extract_to(path, destination, origin=0):
    from xp3 import safe_name
    path = Path(path)
    destination = Path(destination)
    from xp3 import inspect_archive
    stats = inspect_archive(path, entries=False)
    _require(stats['offset'] == origin, '索引位置不符')
    root, staged = _stage(path, destination.parent)
    output_root = Path(tempfile.mkdtemp(prefix='.dt-bb-out-', dir=destination.parent))
    project = output_root / 'project'
    try:
        rc, envelope = _run(['extract', str(staged), str(project), str(int(origin or 0))])
        data = envelope.get('data') if isinstance(envelope.get('data'), dict) else {}
        entries = data.get('entries') if isinstance(data.get('entries'), list) else []
        if not envelope.get('ok') or not entries:
            detail = _diagnose(staged, origin)
            reasons = []
            for item in (data.get('rejected') or [])[:3]:
                if isinstance(item, dict):
                    reasons.append('%s：%s' % (item.get('name', '?'), item.get('reason', '?')))
            extra = '；'.join(part for part in (
                ('拒绝：' + '；'.join(reasons)) if reasons else '',
                detail,
            ) if part)
            raise ValueError('蓝匣无法解密或提取该封包：' +
                             (_message(envelope) or '没有导出可用资源') +
                             (('（' + extra + '）') if extra else '') +
                             '。未收录的 Hxv4 变体需在蓝匣桌面授权加密沙箱共解。')
        _require(rc == 0 and envelope.get('ok') is True, '后端异常退出')
        expected_count = _check_receipt(stats, data, entries)
        rows, names = [], set()
        for item in entries:
            _require(isinstance(item,dict) and isinstance(item.get('name'),str) and item['name'],
                     '无效条目')
            name = item['name']
            name = name.replace('\\', '/')
            try:
                relative = safe_name(name)
            except ValueError:
                raise ValueError('蓝匣资源名称不安全：' + name) from None
            source = (project / relative).resolve()
            try:
                source.relative_to(project.resolve())
            except ValueError:
                raise ValueError('蓝匣资源路径超出输出目录：' + name) from None
            if not source.is_file() or not _regular(source):
                raise ValueError('蓝匣资源缺失或不是普通文件：' + name)
            key = relative.casefold()
            _require(key not in names, '重复路径')
            names.add(key)
            digest = item.get('sha256')
            _require(isinstance(digest,str) and re.fullmatch('[a-fA-F0-9]{64}',digest)
                     and type(item.get('size')) is int and item['size']==source.stat().st_size,
                     '条目缺少有效摘要或大小不符：' + relative)
            rows.append((relative, source, digest.lower()))
        _require(type(data.get('bytes')) is int and
                 sum(item['size'] for item in entries)==data['bytes'], '总长度不符')
        warnings = [w[:240] for w in data['warnings'][:20]]
        return rows, (root, output_root), warnings, stats['files']-expected_count
    except Exception:
        _cleanup(output_root)
        _cleanup(root)
        raise


def extract(path, destination, origin=0):
    """Extract a protected XP3 into a new destination directory."""
    from xp3 import safe_name
    path = Path(path)
    destination = Path(destination)
    rows, roots, warnings, notices = _extract_to(path, destination, origin)
    try:
        with tempfile.TemporaryDirectory(dir=destination.parent, prefix='.dt-xp3-') as temporary:
            stage = Path(temporary) / 'out'
            stage.mkdir()
            manifest = []
            for name, source, expected in rows:
                relative = safe_name(name)
                target = stage / relative
                target.parent.mkdir(parents=True, exist_ok=True)
                if os.path.lexists(target):
                    raise ValueError('资源路径冲突：' + relative)
                shutil.copyfile(source, target)
                with target.open('rb') as stream:
                    digest = hashlib.file_digest(stream, 'sha256').hexdigest()
                _require(digest == expected, '蓝匣资源摘要不符：' + relative)
                manifest.append((relative, target.stat().st_size, digest))
            tree = _tree_id(manifest)
            if os.path.lexists(destination):
                raise FileExistsError(destination)
            stage.rename(destination)
        return dict(ok=True, status='bluebox', complete=True, expected=len(rows), files=len(rows),
                    notices=notices, manifest_sha256=tree, archive=path.name, warnings=warnings)
    finally:
        for root in roots:
            _cleanup(root)


def list_entries(path, origin=0):
    """Extract to a temporary project only to list verified entry names."""
    with tempfile.TemporaryDirectory(prefix='.dt-bb-list-') as temporary:
        destination = Path(temporary) / 'out'
        destination.mkdir()
        rows, roots, _, _ = _extract_to(path, destination, origin)
        try:
            return [dict(name=name, size=source.stat().st_size) for name, source, _ in rows]
        finally:
            for root in roots:
                _cleanup(root)
