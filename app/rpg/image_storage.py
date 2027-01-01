"""Offline format choice. No executable or DLL from the input game is loaded."""
import io
import mmap
import re
from PIL import Image

FORMATS = ('png', 'png-lossy', 'webp', 'webp-lossy', 'auto')
# Upper end of the affected NW builds tested locally, NOT a claimed fix version.
LAST_TESTED_AFFECTED = (0, 82, 0)
_VERSION = re.compile(rb"""(?:%ver\x00|process\.versions\[['"](?:nw|node-webkit)['"]\]\s*=\s*['"])(\d{1,3}\.\d{1,3}\.\d{1,4})(?:\x00%nwver|['"])""")

def nw_version(root):
    dll = root/'nw.dll'
    if not dll.is_file() or dll.is_symlink():
        return None
    try:
        with dll.open('rb') as f, mmap.mmap(f.fileno(), 0, access=mmap.ACCESS_READ) as data:
            # Find the literal first to avoid scanning the whole file with a regex.
            for marker in (b'%ver\0', b"process.versions['node-webkit']", b"process.versions['nw']"):
                pos = data.find(marker)
                if pos >= 0:
                    match = _VERSION.match(data, pos)
                    if match:
                        return tuple(map(int, match[1].split(b'.')))
            pos = data.find(b'Chrome/\0')
            if pos >= 0:
                match = re.match(rb'(\d{2,3})\.\d+\.\d+\.\d+\x00', data[pos+8:pos+40])
                if match and int(match[1]) <= 119:
                    return (0, 0, 0)  # Older Chromium, NW version unavailable.
    except (OSError, ValueError, OverflowError):
        pass
    return None

def resolve_formats(root, fmt, compensate=False):
    """Return independent format, atlas format and loose alpha compensation."""
    if fmt not in FORMATS:
        raise ValueError('无效的图像存储格式')
    if fmt != 'auto':
        return fmt, fmt, False
    version = nw_version(root)
    if version is None or not any(version):
        if any((root/n).is_file() for n in ('nw.pak','nw.dll','icudt.dll')):
            print('auto · 无法确认 NW.js 版本，保留无损 PNG', flush=True)
            return 'png', 'png', False
        return 'auto', 'auto', False
    # Only independent images go through the MV Bitmap compensation path.
    # Leave old-runtime atlases unchanged. Unknown runtimes cannot opt in.
    if version <= LAST_TESTED_AFFECTED:
        supported = compensate and version == (0, 82, 0) and native_webp_supported(root)
        label = '.'.join(map(str,version))
        print('auto · NW.js ' + label + ' · PNG 图集 · 独立图片逐张判断' +
              ('（含 WebP 补偿）' if supported else '（半透明保留 PNG）'), flush=True)
        return 'auto', 'png', supported
    return 'auto', 'auto', False


def resolve(root, fmt):
    return resolve_formats(root, fmt)[0]


def choose(fmt, image):
    if fmt != 'auto':
        return fmt
    # Round-to-nearest vs floor is identical for binary alpha.
    return 'png' if any(image.getchannel('A').histogram()[1:255]) else 'webp'

def reduce_rgb(image, quality):
    # PNG is lossless. For the explicitly lossy preset quantize RGB before encoding.
    # Do not quantize alpha, which palette conversion can silently change.
    steps = 7 + (quality * 120 + 50)//100
    lookup = [round(round(i*steps/255)*255/steps) for i in range(256)]
    return image.point(lookup*3 + list(range(256)))

def encode_atlas(image, fmt, method, quality, profile=None):
    stream = io.BytesIO()
    if fmt.startswith('webp'):
        image.save(stream, 'WEBP', lossless=fmt=='webp', exact=True, method=method,
                   quality=quality, alpha_quality=100, icc_profile=profile or b'')
    else:
        encoded = reduce_rgb(image,quality) if fmt=='png-lossy' else image
        encoded.save(stream, 'PNG', compress_level=3)
    data = stream.getvalue()
    with Image.open(io.BytesIO(data)) as check:
        decoded = check.convert('RGBA')
        if decoded.size!=image.size or decoded.getchannel('A').tobytes()!=image.getchannel('A').tobytes():
            raise ValueError('图集尺寸或透明度变化')
        if not fmt.endswith('-lossy') and decoded.tobytes()!=image.tobytes():
            raise ValueError('图集无损校验失败')
        if fmt.startswith('webp') and check.info.get('icc_profile')!=profile:
            raise ValueError('图集色彩配置变化')
    return data, decoded


def native_webp_supported(root):
    # A 32-bit NW.js cannot load the Windows x64 Node-API plugin used for
    # synchronous full-file reads. Store ordinary WebP files on that path.
    dll=root/'nw.dll'
    if not dll.is_file():
        return not (root/'nw.pak').exists()
    try:
        with dll.open('rb') as f:
            if f.read(2)!=b'MZ':
                return False  # Cannot confirm the addon architecture.
            f.seek(60)
            f.seek(int.from_bytes(f.read(4),'little'))
            return f.read(6)==b'PE\0\0\x64\x86'
    except OSError:
        return False
