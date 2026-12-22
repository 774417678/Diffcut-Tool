import os
import subprocess
from pathlib import Path
from PIL import Image, ImageDraw

os.chdir(Path(__file__).resolve().parent)
im = Image.new('RGBA', (256, 256))
d = ImageDraw.Draw(im)
d.rounded_rectangle((4, 4, 252, 252), 68, '#7956B7')
d.polygon([(40,128),(42,47),(94,80),(162,80),(214,47),(216,128)], '#FAF4FF')
d.rounded_rectangle((40,80,216,210), 66, '#FAF4FF')
for x in (83,173):
    d.rounded_rectangle((x-7,121,x+7,152),7,'#59406F')
d.polygon([(128,135),(134,152),(151,158),(134,165),(128,182),(122,165),(105,158),(122,152)], '#D69A49')
im.save('Game.ico', sizes=[(i,i) for i in (16,24,32,48,64,128,256)])
sources = ['Program.cs','StoragePaths.cs','UpdateCheck.cs','Patch.cs','GameArt.cs','CustomIcon.cs','GameNames.cs','Appearance.cs','LibraryView.cs','SettingsDialog.cs','Folders.cs','DirectoryLabels.cs','QueueWorker.cs','ExportGame.cs','QuickLaunch.cs']
subprocess.run(['C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe','/nologo','/codepage:65001',
                '/target:winexe','/win32manifest:Launcher.manifest','/win32icon:Game.ico','/optimize+','/resource:Mascot.png,Mascot.png',
                '/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',r'/out:app\Diffcut Tool.exe',*sources], check=True)
