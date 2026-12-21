import subprocess,os,json,shutil
from pathlib import Path as P
from PIL import Image,ImageDraw
os.chdir(P(__file__).resolve().parent)
im=Image.new('RGBA',(256,256));d=ImageDraw.Draw(im);d.rounded_rectangle((4,4,252,252),58,'#193040');d.line([(205,84),(128,41),(51,84),(51,172),(128,215),(205,172)],'#63E5BD',23,joint='curve');d.polygon([(109,82),(186,128),(109,174)],'#F5FAFF');im.save('Game.ico',sizes=[(i,i) for i in (16,24,32,48,64,128,256)])
subprocess.run(['C:/Windows/Microsoft.NET/Framework64/v4.0.30319/csc.exe','/nologo','/codepage:65001','/target:winexe','/win32icon:Game.ico','/optimize+','/r:System.Net.Http.dll','/r:System.Web.Extensions.dll',r'/out:app\Diffcut Tool.exe','Program.cs','StoragePaths.cs','UpdateCheck.cs'],check=True)
