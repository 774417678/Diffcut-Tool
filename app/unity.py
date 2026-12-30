import os,sys,json,runpy
from pathlib import Path


def first_delta(folder):
    for base, dirs, files in os.walk(folder):
        dirs[:] = [d for d in dirs if not (Path(base)/d).is_junction()]
        for name in files:
            if name.endswith('.dcu'):
                return Path(base) / name


def packed_codec(entry):
    """Read only the block index. The UnityFS header codec describes the index itself."""
    import pack, unity_diff
    root = entry.parent
    data = entry.stem + '_Data'
    hidden = root / '.diffcut-unity' / data
    if hidden.parent.is_junction() or hidden.parent.is_symlink() or hidden.is_junction() or hidden.is_symlink():
        return None
    if hidden.is_dir():
        archive = hidden / 'data.unity3d.dcu'
        if not archive.is_file():
            # A smaller plain main container can coexist with delta Bundles.
            archive = first_delta(hidden)
        if archive and not archive.is_symlink():
            with archive.open('rb') as f:
                return {1: 'LZMA', 9: 'LZ4HC'}[unity_diff.read_table(f)[1]]
    main = root / data / 'data.unity3d'
    if main.parent.is_junction() or main.parent.is_symlink() or main.is_symlink():
        return None
    with main.open('rb') as f:
        blocks = pack.bundle_header(f)[1]
    modes = {flags & 63 for _, _, flags in blocks} - {0}
    if len(modes) == 1:
        return {1: 'LZMA', 2: 'LZ4', 3: 'LZ4HC'}.get(modes.pop())
    if modes:
        return '混合编码'
    # When all blocks were stored raw, retain the packer's selected profile if recorded.
    marker = root / '_pack_info.json'
    if not marker.is_symlink() and marker.is_file() and marker.stat().st_size <= 4 << 20:
        info = json.loads(marker.read_text(encoding='utf-8-sig'))
        if info.get('format') == 'unityfs-container':
            return {'lzma':'LZMA', 'lz4hc':'LZ4HC'}.get(info.get('container_codec'))
    return '未压缩'

def probe_codecs(entries):
    result = []
    for entry in entries:
        try:
            result.append(packed_codec(Path(entry)))
        except Exception:
            # One missing, locked or unsupported archive must not hide the rest.
            result.append(None)
    return result

if __name__=='__main__':
 if sys.argv[1:] == ['--play']:
  entry=Path(os.environ.pop('DCT_UNITY_ENTRY')).resolve(strict=True)
  cfg=dict(action='unity-play',root=str(entry.parent),exe=entry.name,library_layout=True)
 else:
  cfg=json.loads(sys.stdin.buffer.readline().decode('utf-8-sig'))
 base=Path(__file__).resolve().parent/'engine'/'unityfs-container-portable'
 sys.path[:0]=[str(base/'python'/'diffcut_unity'),str(base)]
 if cfg.get('action')=='unity-codecs':
  print(json.dumps(probe_codecs(cfg['entries'])))
  sys.exit(0)
 root=Path(cfg['root']).resolve();exe=root/cfg['exe'];data=exe.with_name(exe.stem+'_Data')
 library=cfg.get('library_layout') is True
 if library and cfg.get('action') in ('unity-play','unity-restore','unity-repack'):
  data=root/'.diffcut-unity'/data.name
 assert exe.parent==root and exe.is_file() and data.is_dir()
 os.chdir(base);sys.argv=[str(base/'pack.py'),'--root',str(root),'--yes']
 if cfg.get('dest'):sys.argv.extend(['--dest',cfg['dest']])
 if cfg.get('with_bundles') is True:sys.argv.append('--with-bundles')
 if cfg.get('lzma'):sys.argv.append('--lzma')
 if cfg.get('crunch'):
  quality=cfg.get('quality',255)
  if type(quality) is not int or not 1<=quality<=255:
   raise ValueError('无效的 Crunch 参数')
  sys.argv.extend(['--crunch','--quality',str(quality)])
 if cfg.get('preview'):sys.argv.append('--dry-run')
 import pack
 if cfg.get('action')=='unity-play':
  import subprocess,unity_mount
  pack.validate_tree(root)
  session=unity_mount.Mount(data.parent,data,direct=True)
  with session.attach(root/session.source.relative_to(data.parent)):
   status=subprocess.run([str(exe)],cwd=root).returncode
  sys.exit(status)
 if cfg.get('action')=='unity-mount':
  import unity_mount
  if not cfg.get('dest') or cfg.get('preview') or cfg.get('crunch'):
   raise ValueError('Unity 流式运行需要独立会话目录')
  unity_mount.run(root,data,cfg['dest'],direct=cfg.get('direct') is True)
  sys.exit(0)
 if cfg.get('action') in ('unity-diff','unity-restore','unity-repack'):
  import unity_diff
  repack=cfg['action']=='unity-repack'
  if (cfg.get('crunch') and not repack) or cfg.get('preview') or not cfg.get('dest'):
   raise ValueError('Unity 差分需要独立输出目录，仅支持无损处理')
  result=unity_diff.process(root,data,cfg['dest'],'lzma' if cfg.get('lzma') else 'lz4hc',
                            restore=cfg['action']!='unity-diff',repack=repack,
                            delta=cfg.get('unity_diff') is True,crunch=cfg.get('crunch') is True,
                            quality=cfg.get('quality',255),bundles=cfg.get('with_bundles',True) is True,
                            workers=cfg.get('threads',6),library=library)
  print(json.dumps(result))
  sys.exit(0)
 threads=cfg.get('threads',6)
 if type(threads) is not int or not 1<=threads<=16:
  raise ValueError('无效的 Unity 编码线程数')
 sys.argv.extend(['--threads',str(threads)])
 match=pack.locate(root)
 if not match or match[0].resolve()!=root or match[1].resolve()!=data.resolve():raise ValueError('Selected EXE does not match Unity build')
 sys.exit(pack.main())
