"""Create a direct, file-level update from two official portable ZIPs."""
import json
from pathlib import Path
import re
import sys
from zipfile import ZipFile, ZIP_DEFLATED
from app.update import ALLOWED, EXE, LIMIT, sha, validate_versions


def create(previous, current, directory):
    def version(file):
        return re.fullmatch(r'Diffcut-Tool-v([0-9.]+)-Windows-x64.zip', file.name)[1]
    old, new = version(previous), version(current)
    validate_versions(old, new)
    out = directory / f'Diffcut-v{old}-to-v{new}.zip'
    prefix = 'Diffcut Tool/'
    with ZipFile(previous) as a, ZipFile(current) as b:
        def inventory(z):
            return {i.filename: (i.file_size, i.CRC) for i in z.infolist() if not i.is_dir()}
        one, two = inventory(a), inventory(b)
        if one.keys() - two.keys():
            raise ValueError('File removals require a full update')
        changes, data = {}, {}
        for path in sorted(two):
            name = path.removeprefix(prefix)
            if not path.startswith(prefix):
                raise ValueError(path)
            if one.get(path) == two[path] and a.read(path) == b.read(path):
                continue
            if name not in ALLOWED:
                raise ValueError('Full update required: ' + path)
            data[name] = b.read(path)
            changes[name] = [sha(a.read(path)) if path in one else None, sha(data[name])]
        if EXE not in changes or sum(map(len, data.values())) + 65536 > LIMIT:
            raise ValueError('Missing launcher or oversized patch')
        with ZipFile(out, 'x', ZIP_DEFLATED) as patch:
            patch.writestr('update.json', json.dumps({'from': old, 'to': new, 'files': changes}, indent=2))
            for name, contents in data.items():
                patch.writestr(name, contents)
    return out


if __name__ == '__main__':
    print(create(Path(sys.argv[1]), Path(sys.argv[2]), Path.cwd()))
