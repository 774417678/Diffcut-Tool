"""Build and exercise the packaged Windows quick-launch flow in an isolated directory."""
from pathlib import Path
import hashlib
import json
import shutil
import subprocess
import sys
import tempfile
import time
import zipfile

ROOT = Path(__file__).resolve().parents[1]
CSC = 'C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe'
PREFIX = 'Diffcut Tool/'


def run(args, **kwargs):
    subprocess.run(args, check=True, timeout=60, **kwargs)


def wait_for(path):
    for _ in range(100):
        if path.is_file() and path.stat().st_size:
            return path.read_text(encoding='utf-8-sig')
        time.sleep(.1)
    raise AssertionError(f'Game did not start: {path}')


def verify(baseline, dest):
    dest.mkdir(parents=True, exist_ok=True)
    with tempfile.TemporaryDirectory(dir=dest) as tmp:
        tmp = Path(tmp)
        build = tmp/'build'
        (build/'app').mkdir(parents=True)
        sources = sorted(ROOT.glob('*.cs'))
        for p in [*sources, ROOT/'build.py', ROOT/'Launcher.manifest', ROOT/'Mascot.png']:
            shutil.copyfile(p, build/p.name)
        run([sys.executable,'-B','build.py'], cwd=build)
        references = ['/r:System.Net.Http.dll','/r:System.Web.Extensions.dll']
        out = tmp/'gui'
        out.mkdir()
        run([CSC,'/nologo','/codepage:65001','/main:PickerTests','/resource:Mascot.png,Mascot.png',*references,'/out:'+str(out/'PickerTests.exe'),*[p.name for p in sources],ROOT/'tests'/'PickerTests.cs'], cwd=build)
        run([out/'PickerTests.exe'], cwd=out)
        exe = build/'app'/'Diffcut Tool.exe'
        release = tmp/'Diffcut-Tool-v2.5.2-Windows-x64.zip'
        replacements = {'Diffcut Tool.exe': exe, 'README.md': ROOT/'app'/'README.md'}
        with zipfile.ZipFile(baseline) as old, zipfile.ZipFile(release,'w',zipfile.ZIP_DEFLATED) as new:
            assert old.testzip() is None
            for info in old.infolist():
                name = info.filename.removeprefix(PREFIX)
                new.writestr(info, replacements[name].read_bytes() if name in replacements else old.read(info))
        install = tmp/'installation 中文 %PATH%!'
        with zipfile.ZipFile(release) as z:
            assert z.testzip() is None
            z.extractall(install)
        tool = install/PREFIX/'Diffcut Tool.exe'
        child_source = tmp/'Probe.cs'
        child_source.write_text('using System;using System.IO;class Probe { static void Main(){ File.WriteAllText("started.txt",Environment.CurrentDirectory+"\\n"+Environment.GetEnvironmentVariable("DIFFCUT_RPG_HOME")+"\\n"+Environment.GetEnvironmentVariable("DIFFCUT_NW_ROOT")); }}',encoding='ascii')
        game = tmp/'Original Game'
        game.mkdir()
        entry = 'Game 中文 %PATH%!.exe'
        run([CSC,'/nologo','/target:winexe','/out:'+str(game/entry),str(child_source)])
        (game/'.diffcut-entry').write_text(entry,encoding='utf-8-sig')
        harness = tmp/'Harness.cs'
        harness.write_text('using System; class Harness { [STAThread] static void Main(string[] args) { var game=Library.ResolveDirectGame(args[0],null); game.name=args[2]; Library.WriteLaunchShortcut(game,args[1]); Library.WriteLaunchShortcut(game,args[1]); } }',encoding='ascii')
        run([CSC,'/nologo','/codepage:65001','/main:Harness',*references,'/out:'+str(tmp/'Harness.exe'),*[p.name for p in sources],harness], cwd=build)
        run([tmp/'Harness.exe',game,tool,'测试:显示名'],cwd=tmp)
        scripts = sorted(game.glob('*.cmd'),key=lambda p:len(p.name))
        assert [p.name for p in scripts]==['测试_显示名快捷启动.cmd','测试_显示名快捷启动 (2).cmd']
        detached = tmp/'Detached'
        detached.mkdir()
        shutil.copyfile(scripts[0],detached/'shortcut.cmd')
        run(['cmd.exe','/d','/c','shortcut.cmd'],cwd=detached)
        marker = game/'started.txt'
        assert Path(wait_for(marker).splitlines()[0])==game
        marker.unlink()
        moved = tmp/'Library moved'/'工作室 & 100% !'/'Game A'
        moved.parent.mkdir(parents=True)
        game.rename(moved)
        marker = moved/'started.txt'
        run([tool,'--launch',moved],cwd=tmp)
        assert Path(wait_for(marker).splitlines()[0])==moved
        marker.unlink()
        run([tool,'--launch'],cwd=moved)
        assert Path(wait_for(marker).splitlines()[0])==moved
        marker.unlink()
        # With the original directory gone, the shortcut resolves the adjacent game.
        run(['cmd.exe','/d','/c',scripts[0].name],cwd=moved)
        assert Path(wait_for(marker).splitlines()[0])==moved
        marker.unlink()
        (moved/'js').mkdir()
        (moved/'js'/'rmmz_core.js').touch()
        (moved/'js'/'cgt-index.json').touch()
        (moved/'.diffcut-loader').touch()
        (moved/'index.html').write_text('<html><body></body></html>',encoding='ascii')
        dictionary = moved/'translation 中文.json'
        dictionary.write_text(json.dumps({'Original':'译文'},ensure_ascii=False),encoding='utf-8')
        run([tool,'--launch',moved,'--translation',dictionary.name],cwd=tmp)
        record = wait_for(marker).splitlines()
        assert Path(record[0])==moved and Path(record[1])==tool.parent/'rpg'
        assert (moved/'diffcut-translation.json').read_bytes()==dictionary.read_bytes()
        assert 'cgt-translation.js' in (moved/'index.html').read_text()
        print('Validated explicit/default directory, detached and moved CMD, display-name filename, external loader and translation import',flush=True)
        final = dest/release.name
        with final.open('xb') as f, release.open('rb') as src:
            shutil.copyfileobj(src,f)
        print(final, hashlib.sha256(final.read_bytes()).hexdigest(), flush=True)


if __name__=='__main__':
    verify(Path(sys.argv[1]).resolve(),Path(sys.argv[2]).resolve())
