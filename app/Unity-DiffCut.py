import json
from pathlib import Path
import subprocess
import sys


def main():
    path = sys.argv[1] if len(sys.argv) == 2 and sys.argv[1] else input('请拖入 Unity 游戏 EXE 并按回车\n')
    exe = Path(path.strip().strip('"')).resolve(strict=True)
    root = exe.parent
    if exe.suffix.lower() != '.exe' or not (root/(exe.stem+'_Data')).is_dir():
        raise ValueError('请选择与 _Data 目录同名的游戏 EXE')
    print('1  LZ4HC 差分裁剪\n2  LZMA 差分裁剪\n3  完整还原\n4  按需运行（实验）')
    choice = input('输入序号，其他键退出\n').strip()
    modes = {'1': ('unity-diff', 'DC-LZ4HC'), '2': ('unity-diff', 'DC-LZMA'),
             '3': ('unity-restore', 'Restored'), '4': ('unity-mount', 'Session')}
    if choice not in modes:
        return
    action, suffix = modes[choice]
    dest = root.with_name(root.name+'-'+suffix)
    if dest.exists():
        raise FileExistsError('目标目录已存在，请先将它改名并保留存档\n'+str(dest))
    print('输出目录', dest, flush=True)
    cfg = dict(root=str(root), exe=exe.name, dest=str(dest), action=action,
               lzma=choice=='2', unity_diff=choice in ('1','2'), direct=True)
    cmd = [sys.executable, '-I', '-B', '-X', 'utf8', 'unity.py']
    data = json.dumps(cfg).encode()+b'\n'
    if choice != '4':
        subprocess.run(cmd, input=data, check=True)
        print('已完成', dest)
        return
    print('资源挂载为只读。会话目录保留本地写入，存档需自行同步。游戏退出前请保持此窗口打开。')
    with subprocess.Popen(cmd, stdin=subprocess.PIPE, stdout=subprocess.PIPE) as host:
        try:
            host.stdin.write(data)
            host.stdin.flush()
            ready = json.loads(host.stdout.readline())
            if not ready.get('ready') or Path(ready['root']) != dest:
                raise RuntimeError('挂载失败')
            subprocess.run([dest/exe.name], cwd=dest, check=True)
        finally:
            host.stdin.close()
            print(host.stdout.read().decode('utf8', errors='replace'))
        if host.wait():
            raise RuntimeError('资源读取或卸载失败，请检查上方日志')


if __name__ == '__main__':
    try:
        main()
    except Exception as error:
        print('操作失败', error)
        sys.exit(1)
