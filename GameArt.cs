using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

// Load icon resources as data. Never launch a game or follow a manifest outside its directory.
internal static partial class GameArt {
    [DllImport("shell32.dll", CharSet=CharSet.Unicode)]
    static extern uint ExtractIconEx(string path, int index, out IntPtr large, out IntPtr small, uint count);
    [DllImport("user32.dll")] static extern bool DestroyIcon(IntPtr handle);

    static string Local(string root, string relative) {
        if (String.IsNullOrWhiteSpace(relative) || relative.Contains(":") || Path.IsPathRooted(relative)) return null;
        string result = root;
        foreach (var part in relative.Replace('/', '\\').Split('\\')) {
            if (part == "." || part == "") continue;
            if (part == ".." || part.TrimEnd(' ', '.') != part) return null;
            result = Path.Combine(result, part);
            if ((!File.Exists(result) && !Directory.Exists(result)) || (File.GetAttributes(result) & FileAttributes.ReparsePoint) != 0) return null;
        }
        return File.Exists(result) ? result : null;
    }
    static string Manifest(string root) {
        try {
            var path = Local(root,"package.json");
            if (path == null || new FileInfo(path).Length > 262144) return null;
            var doc = new JavaScriptSerializer { RecursionLimit=32 }.DeserializeObject(File.ReadAllText(path)) as Dictionary<string,object>;
            object window, icon;
            if (doc != null && doc.TryGetValue("window",out window) && window is Dictionary<string,object>
                && ((Dictionary<string,object>)window).TryGetValue("icon",out icon)) return icon as string;
        } catch (Exception) { }
        return null;
    }
    static Bitmap Extract(string path) {
        IntPtr large=IntPtr.Zero, small=IntPtr.Zero;
        try {
            var count=ExtractIconEx(path,0,out large,out small,1);
            if (count==0 || count==uint.MaxValue || large==IntPtr.Zero) return null;
            using (var icon=Icon.FromHandle(large)) return icon.ToBitmap();
        } finally {
            if (large!=IntPtr.Zero) DestroyIcon(large);
            if (small!=IntPtr.Zero && small!=large) DestroyIcon(small);
        }
    }
    static Bitmap ImageFile(string root, string relative) {
        try {
            string path=Local(root,relative);
            if (path==null || new FileInfo(path).Length>4194304) return null;
            if (path.EndsWith(".ico",StringComparison.OrdinalIgnoreCase)) return Extract(path);
            if (!path.EndsWith(".png",StringComparison.OrdinalIgnoreCase)) return null;
            using (var stream=File.OpenRead(path)) {
                byte[] header=new byte[24];
                if (stream.Read(header,0,24)!=24 || BitConverter.ToUInt64(header,0)!=0x0a1a0a0d474e5089UL) return null;
                for (int i=16;i<=20;i+=4)
                    if (header[i]!=0 || header[i+1]!=0 || header[i+2]*256+header[i+3]>2048) return null;
                stream.Position=0;
                using (var input=Image.FromStream(stream)) {
                    var output=new Bitmap(64,64);
                    using (var g=Graphics.FromImage(output)) {
                        int w=input.Width*64/Math.Max(input.Width,input.Height), h=input.Height*64/Math.Max(input.Width,input.Height);
                        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                        g.DrawImage(input,(64-w)/2,(64-h)/2,w,h);
                    }
                    return output;
                }
            }
        } catch (Exception) { return null; }
    }
    internal static Bitmap Read(Game game) {
        try {
            var custom=ImageFile(Library.GameFolder,CustomName(game));
            if(custom!=null)return custom;
        } catch(Exception) { }
        return Automatic(game);
    }
    internal static Bitmap Automatic(Game game) {
        try {
            string root=game.Root;
            if ((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0) return null;
            if (game.engine=="MV" || game.engine=="MZ") {
                foreach (string name in new[]{Manifest(root),"www/icon/icon.png","icon/icon.png","icon.png","icon.ico"}) {
                    var picture=ImageFile(root,name);
                    if (picture!=null) return picture;
                }
                // Shared copies no longer have a local executable. Use their original build, not the launcher.
                if (game.Shared) {
                    var file=Local(Library.RuntimeFolder,game.RuntimeKey()+"/nw.exe");
                    return file==null ? null : Extract(file);
                }
            }
            var exe=Local(root,Path.GetFileName(game.exe));
            return (exe==null ? null : Extract(exe)) ?? ImageFile(root,"icon.ico") ?? ImageFile(root,"icon.png");
        } catch (Exception) { return null; }
    }
}
