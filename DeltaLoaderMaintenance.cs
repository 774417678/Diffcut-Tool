using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

internal static class DeltaLoaderMaintenance {
    // Published embedded loaders plus the Windows native PNG test package. Normalize CRLF/BOM only.
    static readonly HashSet<string> Older = new HashSet<string> {
        "e38561f1b794e5218808420925553bd23a18091306aa50c9de7fa2b02329e2b8",
        "85f939e92bc2fe7bfa499c5e0078230240e124b1830ae1c24c13020f6aa6aa14",
        "50a59f2cab8d71aa083ff1cf41574704cc3637bc1b320b3f371de16f0ead588f",
        "f4a3f672bfb1ef6f5be8513be4283b4b72848131b7ad5a7c33cae5fbec2680e8",
        "a20eb5dd08973e4b0233d3a1d56999bcb85597ac031e33d318f1e99a6db9f5af",
        "5154fa2a4ce2fd66fd29b4d6d71b12a934772041244c3cc6a527d608dfcb23bd",
        "5d549a1d195949ff60a84a8e3c1c381243fded921539f04ab41b8a8d6e3f8359",
        "40afc301f9679ac3b7a9f80cd4edb336bd9277a5f1e8df31faba6a4c4f55ee11",
        "bb5e11b21f6099bdda5a3d34aad2e7cbea871dc91776bbd4925897a19bc29979",
        "14945c1df7a4590658dec9f06a691313e70b35a6c7842bdad330bfcf2192e624",
        "a042615c767e5bc5e1d1852a32de69387774059dc5443cf4fd04c2bfe1c75af2",
        "681dc41cdf9de44e718bcd8662b3a150fc186bfa072b6d433cd0a0be709139aa",
        "f5fea6eff434e45e6d45d3ac3d5478d3e317b924e4248b9b6bf3a2fc9d70c29e",
        "4f7b775206c5156d396819c5552df00cd53ebed74c4b86f5ab5691d2e903d992"
    };
    // The supported upgrade target ships alongside this launcher. Update together with the legacy list on the next loader release.
    const string BundledId="28dc8e9bda740e674ac68f7f1195fa44fbe1dd58856f822d9594b7ed279d4b29";
    const string Tag="<script src=\"js/cgt-delta.js\"></script>";
    internal sealed class Candidate {
        internal readonly Game Game;
        internal readonly string Path, Original;
        internal Candidate(Game game,string path,string original) {Game=game;Path=path;Original=original;}
    }
    static string Digest(byte[] bytes) {
        using(var sha=SHA256.Create())return BitConverter.ToString(sha.ComputeHash(bytes)).Replace("-","").ToLowerInvariant();
    }
    static string Fingerprint(byte[] bytes) {
        var text=new UTF8Encoding(false,true).GetString(bytes);
        if(text.Length!=0 && text[0]=='\ufeff')text=text.Substring(1);
        return Digest(Encoding.UTF8.GetBytes(text.Replace("\r\n","\n")));
    }
    static bool SafeFile(string root,string path) {
        var dir=Path.GetDirectoryName(path);
        var prefix=Path.GetFullPath(root).TrimEnd('\\')+"\\";
        if(!Path.GetFullPath(path).StartsWith(prefix,StringComparison.OrdinalIgnoreCase) || !File.Exists(path))return false;
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
        for(var parent=new DirectoryInfo(dir);parent!=null;parent=parent.Parent)
            if((parent.Attributes&FileAttributes.ReparsePoint)!=0)return false;
        return true;
    }
    static byte[] ReadSmall(string path,int max) {
        using(var f=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read)) {
            if(f.Length==0 || f.Length>max)throw new IOException("文件大小不符合加载器格式。");
            var bytes=new byte[(int)f.Length];int pos=0,n;
            while(pos<bytes.Length && (n=f.Read(bytes,pos,bytes.Length-pos))>0)pos+=n;
            if(pos!=bytes.Length)throw new IOException("读取时文件发生变化。");
            return bytes;
        }
    }
    internal static byte[] Bundled(string source) {
        var bytes=ReadSmall(source,256*1024);
        var id=Fingerprint(bytes);
        if(id!=BundledId)
            throw new IOException("本机加载器不是可用于更新的版本。");
        return bytes;
    }
    internal static Candidate Inspect(string root,Game g) {
        if(!SafeFile(root,g.exe) || g.ExternalLoader || !(g.UsesDeltaLoader || g.UsesWebPCompensation))return null;
        var core=g.engine=="MV"?"rpg_core.js":"rmmz_core.js";
        var web=g.Has("www/js/"+core)?Path.Combine(g.Root,"www"):g.Root;
        var js=Path.Combine(web,"js");var loader=Path.Combine(js,"cgt-delta.js");
        if(!SafeFile(root,loader))return null;
        if(g.HasDelta) {
            if(!SafeFile(root,Path.Combine(js,"cgt-index.json")) || !SafeFile(root,Path.Combine(js,"cgt-png","png.js")))return null;
        } else if(g.engine!="MV" || !SafeFile(root,Path.Combine(js,"cgt-webp.json")))return null;
        var bytes=ReadSmall(loader,256*1024);var normalized=Fingerprint(bytes);
        if(normalized==BundledId || !Older.Contains(normalized))return null;
        var html=Path.Combine(web,"index.html");
        if(!SafeFile(root,html))return null;
        var page=Encoding.UTF8.GetString(ReadSmall(html,2*1024*1024));
        if(page.IndexOf(Tag,StringComparison.Ordinal)<0 || page.IndexOf(Tag,StringComparison.Ordinal)!=page.LastIndexOf(Tag,StringComparison.Ordinal))return null;
        return new Candidate(g,loader,Digest(bytes));
    }
    internal static string Replace(string root,Candidate expected,byte[] bundled) {
        var current=Inspect(root,Game.Read(expected.Game.exe));
        if(current==null || current.Original!=expected.Original || !String.Equals(current.Path,expected.Path,StringComparison.OrdinalIgnoreCase))
            throw new IOException("加载器已变化，未覆盖。");
        var nonce=Guid.NewGuid().ToString("N");
        var temp=current.Path+"."+nonce+".tmp";
        var backup=current.Path+"."+nonce+".bak";
        try {
            using(var file=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                file.Write(bundled,0,bundled.Length);file.Flush(true);
            }
            // Keep other writers out while rechecking, but allow the atomic rename.
            using(var original=new FileStream(current.Path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete)) {
                using(var sha=SHA256.Create()) {
                    if(BitConverter.ToString(sha.ComputeHash(original)).Replace("-","").ToLowerInvariant()!=expected.Original)
                        throw new IOException("加载器已变化，未覆盖。");
                }
                File.Replace(temp,current.Path,backup);
            }
            return backup;
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

public partial class Library {
    List<DeltaLoaderMaintenance.Candidate> pendingLoaders;
    string pendingLoaderRoot;
    byte[] pendingLoaderBytes;
    async void CheckEmbeddedLoaders() {
        var root=GameFolder;var snapshot=games.ToArray();var token=update.Token;
        try {
            var source=Path.Combine(Base,"rpg","delta-bridge.js");
            if(!File.Exists(source))return;
            var bytes=await Task.Run(()=>DeltaLoaderMaintenance.Bundled(source),token);
            var results=await Task.Run(()=>{
                var found=new List<DeltaLoaderMaintenance.Candidate>();
                var seen=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                foreach(var game in snapshot) {
                    token.ThrowIfCancellationRequested();
                    if(!(game.UsesDeltaLoader || game.UsesWebPCompensation) || !seen.Add(game.Root))continue;
                    try {var candidate=DeltaLoaderMaintenance.Inspect(root,game);if(candidate!=null)found.Add(candidate);}
                    catch(IOException){} catch(UnauthorizedAccessException){} catch(ArgumentException){}
                }
                return found;
            },token);
            if(IsDisposed || token.IsCancellationRequested || !Paths.Equals(root,GameFolder) || results.Count==0)return;
            pendingLoaderRoot=root;pendingLoaderBytes=bytes;pendingLoaders=results;
            OfferEmbeddedLoaderUpdate();
        } catch(OperationCanceledException){} catch(Exception ex){if(!IsDisposed)Append("检查差分加载器失败："+ex.Message);}
    }
    async void OfferEmbeddedLoaderUpdate() {
        if(pendingLoaders==null || busy || updating || launching!=0 || IsDisposed || !Enabled || Form.ActiveForm!=this)return;
        var candidates=pendingLoaders;var root=pendingLoaderRoot;var bytes=pendingLoaderBytes;
        pendingLoaders=null;pendingLoaderRoot=null;pendingLoaderBytes=null;
        if(!Paths.Equals(root,GameFolder))return;
        var shown=String.Join("\r\n",candidates.Take(8).Select(c=>c.Game.name));
        if(candidates.Count>8)shown+="\r\n…";
        if(MessageBox.Show(this,"发现 "+candidates.Count+" 个游戏内置了旧版差分或 WebP 加载器：\r\n"+shown+
            "\r\n\r\n请先退出这些游戏。是否更新为本机新版加载器？只替换加载器，并在原目录保留 .bak 备份；不修改差分资源或存档。",
            "差分加载器更新",MessageBoxButtons.YesNo,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
        busy=true;Enabled=false;
        try {
            var results=await Task.Run(()=>candidates.Select(c=>{
                try {return new { Ok=true, Text=c.Game.name+"：已更新，备份 "+DeltaLoaderMaintenance.Replace(root,c,bytes) };}
                catch(Exception ex){return new { Ok=false, Text=c.Game.name+"：未更新，"+ex.Message };}
            }).ToArray());
            if(IsDisposed)return;
            foreach(var result in results)Append(result.Text);
            int ok=results.Count(r=>r.Ok);
            MessageBox.Show(this,"已更新 "+ok+" / "+results.Length+" 个图像加载器。"+(ok<results.Length?"未更新的项目请查看日志。":"重新启动游戏后生效。"),"差分加载器更新");
        } finally {busy=false;if(!IsDisposed){Enabled=true;ShowSelection();}}
    }
}
