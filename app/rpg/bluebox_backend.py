"""Optional BlueBox CLI v1 adapter. No implicit fallback from native readers."""
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys

BASE = Path(__file__).resolve().parents[1]
ACTIONS = ('capabilities', 'scan', 'decode', 'extract')


def _cli():
    override = os.environ.get('DCTOOL_BLUEBOX_CLI')
    portable = BASE / 'bluebox' / 'full' / 'bluebox-cli.exe'
    config = BASE / 'bluebox' / 'backend.local.json'
    if override:
        path = Path(override)
    elif portable.is_file():
        path = portable
    elif config.is_file():
        path = Path(json.loads(config.read_text(encoding='utf-8-sig'))['cli'])
    else:
        path = portable
    if not path.is_absolute() or path.name.lower() != 'bluebox-cli.exe' or not path.is_file():
        raise FileNotFoundError('缺少蓝匣完整版，请设置 DCTOOL_BLUEBOX_CLI 为 bluebox-cli.exe 的绝对路径')
    return path.resolve(strict=True)


def _path(value):
    if not isinstance(value, str) or not Path(value).is_absolute():
        raise ValueError('path / dest 需要绝对路径')
    return Path(value).resolve()


def _member(dest, name):
    if not isinstance(name, str) or not name:
        raise ValueError('蓝匣输出清单路径为空')
    p = (dest / name).resolve(strict=True)
    if not p.is_relative_to(dest) or not p.is_file():
        raise ValueError('蓝匣产物缺失或超出输出目录')
    return p


def _verify(action, data, dest):
    if action == 'decode':
        outputs = data.get('outputs') or []
        if not outputs:
            raise ValueError('蓝匣未生成解码文件')
        for record in outputs:
            p = _member(dest, record['relativePath'])
            with p.open('rb') as f:
                digest = hashlib.file_digest(f, 'sha256').hexdigest()
            if digest != record['sha256'].lower() or p.stat().st_size != record['bytes']:
                raise ValueError('解码产物摘要或长度不符')
        return {'verifiedFiles': len(outputs)}
    if data.get('diagnosticOnly') or data.get('outcome') != 'completed':
        raise ValueError('蓝匣项目未完整提取，请检查 outcome 和 extractionGaps')
    _member(dest, 'bluebox.project.json')
    manifest = _member(dest, 'assets.jsonl')
    exported = rows = 0
    with manifest.open(encoding='utf-8-sig') as f:
        for line in f:
            if not line.strip():
                continue
            record = json.loads(line)
            rows += 1
            if record.get('rawPath'):
                _member(dest, record['rawPath'])
                exported += 1
    if not exported:
        raise ValueError('项目中没有已落盘的原始资源')
    return {'manifest': str(manifest), 'records': rows, 'rawFiles': exported}


def run(request):
    """Accept one dict and return a protocol-1 reply; never start the desktop UI."""
    response = {'protocol': 1, 'backend': 'bluebox', 'ok': False}
    try:
        if not isinstance(request, dict) or request.get('action') not in ACTIONS:
            raise ValueError('支持的 action: ' + ', '.join(ACTIONS))
        action = response['action'] = request['action']
        allowed = {'action', 'timeout'}
        args = [action]
        dest = None
        if action != 'capabilities':
            allowed.add('path')
            source = _path(request.get('path'))
            if not (source.is_file() if action == 'decode' else source.is_dir()):
                raise ValueError('decode 需要现有文件，scan / extract 需要现有目录')
            args.extend([str(source), '--quiet'])
        if action in ('decode', 'extract'):
            allowed.add('dest')
            dest = _path(request.get('dest'))
            if dest.is_relative_to(source) or source.is_relative_to(dest) or os.path.lexists(dest):
                raise ValueError('dest 必须是与来源分离且不存在的新目录')
            args.extend(['--output', str(dest)])
        if action == 'decode':
            allowed.update(('format', 'expected_size'))
            fmt = request.get('format', 'auto')
            if not isinstance(fmt, str) or not re.fullmatch(r'[a-zA-Z0-9][a-zA-Z0-9_./:+-]{0,95}', fmt):
                raise ValueError('无效 format')
            args.extend(['--format', fmt])
            if 'expected_size' in request:
                size = request['expected_size']
                if type(size) is not int or not 1 <= size <= 134217728:
                    raise ValueError('expected_size 超出范围')
                args.extend(['--expected-size', str(size)])
        if action == 'extract':
            args.extend(['--no-compose', '--no-semantic'])
        if request.keys() - allowed:
            raise ValueError('未知参数: ' + ', '.join(sorted(request.keys() - allowed)))
        timeout = request.get('timeout', 3600 if action == 'extract' else 300)
        if type(timeout) is not int or not 1 <= timeout <= 86400:
            raise ValueError('timeout 必须是 1–86400 秒的整数')
        cli = _cli()
        if dest:
            dest.mkdir(parents=True, exist_ok=False)
            response['dest'] = str(dest)
        process = subprocess.run([str(cli), *args], cwd=cli.parent, stdin=subprocess.DEVNULL,
                                 capture_output=True, timeout=timeout,
                                 creationflags=getattr(subprocess, 'CREATE_NO_WINDOW', 0))
        response['exitCode'] = process.returncode
        try:
            result = json.loads(process.stdout.decode('utf-8-sig'))
        except (ValueError, UnicodeError):
            raise ValueError('蓝匣未返回 JSON: ' + process.stderr[:512].decode('utf-8', 'replace')) from None
        if not isinstance(result, dict) or result.get('schemaVersion') != 1 or result.get('command') != action:
            raise ValueError('蓝匣响应协议或命令不匹配')
        response.update(version=result.get('appVersion'), partial=bool(result.get('partial')),
                        warnings=result.get('warnings', []), data=result.get('data'))
        if process.returncode or result.get('exitCode') != 0 or result.get('ok') is not True or response['partial']:
            response['error'] = result.get('error') or '蓝匣只完成部分操作或返回失败'
            return response
        if not isinstance(response['data'], dict):
            raise ValueError('蓝匣缺少数据对象')
        if dest:
            response.update(_verify(action, response['data'], dest))
        response['ok'] = True
    except subprocess.TimeoutExpired:
        response['error'] = '蓝匣处理超时'
    except (OSError, ValueError, TypeError, KeyError, RuntimeError, AttributeError) as exc:
        response['error'] = str(exc)
    return response


if __name__ == '__main__':
    try:
        reply = run(json.loads(sys.stdin.buffer.readline().decode('utf-8-sig')))
    except ValueError as exc:
        reply = {'protocol': 1, 'ok': False, 'error': str(exc)}
    print(json.dumps(reply, ensure_ascii=True, separators=(',', ':')))
    sys.exit(0 if reply['ok'] else 1)
