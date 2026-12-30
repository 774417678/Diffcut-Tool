using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Linq;
using System.Security.Cryptography;
internal static partial class DiskLayer {
    [StructLayout(LayoutKind.Sequential)] struct Info {internal uint Algorithm,Flags;}
    [DllImport("Wofutil.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int WofIsExternalFile(string path,out int ext,out uint provider,out Info info,ref uint length);
    [DllImport("Wofutil.dll",ExactSpelling=true)]
    static extern int WofSetFileDataLocation(SafeFileHandle handle,uint provider,ref Info info,uint length);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int kind,out Standard info,int size);
    [StructLayout(LayoutKind.Sequential)] struct Standard {
        internal long alloc,length; internal uint links; internal byte pending,dir;
    }
    internal static bool Single(FileStream stream) {
        Standard v;
        return GetFileInformationByHandleEx(stream.SafeFileHandle,1,out v,Marshal.SizeOf(typeof(Standard))) && v.links==1;
    }
    internal static int State(string path) {
        uint provider,len=8;int ext;Info v;
        try {
            int hr=WofIsExternalFile(path,out ext,out provider,out v,ref len);
            if(hr<0)return -1;
            return ext==0?0:provider==2 && len>=4 && len<=8 && v.Algorithm==1?1:2;
        } catch(DllNotFoundException){return -1;} catch(EntryPointNotFoundException){return -1;}
    }
    internal static int Set(FileStream file){
        var v=new Info{Algorithm=1};
        return WofSetFileDataLocation(file.SafeFileHandle,2,ref v,8);
    }
    internal sealed class Stats {
        internal int Files,Ntfs,Lzx; internal long Logical,Actual;
        internal string Label {get{return (Ntfs>0?"NTFS "+Ntfs+" 项  ":"")+(Lzx>0?"LZX "+Lzx+" 项":"");}}
    }
    internal static Stats Measure(string root,CancellationToken token){
        var t=new Stats();
        foreach(var f in Walk(new DirectoryInfo(root),token,false)){
            long bytes=f.Length;
            long used=bytes==0?0:GodotSpace.Actual(f.FullName);
            if((f.Attributes&FileAttributes.Compressed)!=0)t.Ntfs++;
            else if(used!=bytes && State(f.FullName)==1)t.Lzx++;
            t.Logical+=bytes;t.Actual+=used;t.Files++;
        }
        return t;
    }
    internal static IEnumerable<FileInfo> Walk(DirectoryInfo dir,CancellationToken token,bool statics){
        if((dir.Attributes & FileAttributes.ReparsePoint)!=0)throw new IOException("不处理链接目录");
        foreach(var item in dir.EnumerateFileSystemInfos()){
            token.ThrowIfCancellationRequested();
            if((item.Attributes&FileAttributes.ReparsePoint)!=0 || item.Name==".diffcut-size.txt" ||
               item.Name==".delta-user" || item.Name==".rvf-user")continue;
            var child=item as DirectoryInfo;
            if(child!=null){
                if(statics && Mutable(item.Name))continue;
                foreach(var file in Walk(child,token,statics))yield return file;
            } else if(!statics || StaticFile((FileInfo)item))yield return (FileInfo)item;
        }
    }
    static readonly HashSet<string> extensions=new HashSet<string>((".exe .dll .pck .xp3 .rgssad .rgss2a .rgss3a .rpa .rpyc .pak .ucas .utoc .vpk .obb .jar .asar .nw .node .binres .rbpack .pac .dcu .wem .mpg .mpeg .bk2 .bank .bnk .css .bdl .bundle .unity3d .unityweb .assets .ress .resource .res .datapack .ctex .stex .scn .tres .tscn .gdextension .gdc .rpgmvp .rpgmvm .rpgmvo .png_ .ogg_ .m4a_ .rvdata .rvdata2 .rxdata .ttf .otf .woff .woff2 .png .bmp .webp .jpeg .jpg .dds .tga .gif .ico .svg .avif .ogg .ogv .wav .mp3 .flac .m4a .opus .webm .mp4 .avi .wmv .mkv .shader .shaders .wasm .glb .gltf .fbx .atlas .anim .mesh .bytes .vfs .lz4 .zst .rvg .rvf").Split(' '),StringComparer.OrdinalIgnoreCase);
    static readonly string[] mutable={"save","存档","cache","缓存","log","日志","temp","tmp","profile","user","userdata","playerdata","appdata","playerprefs","settings","config","prefs","preference","backup","screenshots","crash","dump","autosave","update","patcher","download","browser","cookie","localstorage","local storage","session","persistent","database","history","replay","record","slot","progress","sandbox","mod","upload","workshop","checkpoint","shadercache","webstorage","cloud","custom","screenshot","capture","thumbnail","runtimecache","writable","saved","streamingcache","recent","stats","systemdata","globaldata","playerlog","screens","screenrecord","存檔","日誌","緩存","persistentdata","saves","savedata","localstate","tempfiles","screenshots","savedgames","autosaves","preferences","recordings","游戏存档","savedata","localappdata","crashreports"};
    internal static bool Mutable(string name){
        string s=name.ToLowerInvariant().TrimStart('.','_').Replace("-","").Replace("_","").Replace(" ","");
        if(s.StartsWith("file") && s.Length>4 && s.Substring(4).All(char.IsDigit))return true;
        return mutable.Any(p=>s.StartsWith(p,StringComparison.Ordinal)||s.EndsWith(p,StringComparison.Ordinal)) ||
            s.Contains("save") || s.Contains("cache") || s.Contains("userdata") || s.Contains("profile") || s.Contains("存档") || s.Contains("存檔") || s.Contains("screenshot") || s.Contains("config") || s.Contains("settings") || s.Contains("checkpoint");
    }
    internal static bool StaticFile(FileInfo f){
        if(f.Length<4096 || (f.Attributes&(FileAttributes.Temporary|FileAttributes.Encrypted|FileAttributes.ReparsePoint))!=0)return false;
        var stem=Path.GetFileNameWithoutExtension(f.Name);
        if(Mutable(stem))return false;
        if(extensions.Contains(f.Extension))return true;
        if(f.Directory.Name.Equals("js",StringComparison.OrdinalIgnoreCase) &&
            f.Extension.Equals(".js",StringComparison.OrdinalIgnoreCase) &&
            (stem.StartsWith("rpg_",StringComparison.OrdinalIgnoreCase)||stem.StartsWith("rmmz_",StringComparison.OrdinalIgnoreCase)))return true;
        if(f.Directory.Name.Equals("data",StringComparison.OrdinalIgnoreCase) &&
            f.Extension.Equals(".json",StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(stem,@"^(Map\d+|MapInfos|Actors|Tilesets|Animations|Enemies|CommonEvents|Troops|Skills|Items|Weapons|Armors|States|Classes)$",System.Text.RegularExpressions.RegexOptions.IgnoreCase))return true;
        string s=f.Name.ToLowerInvariant();
        return s=="data.unity3d" || s=="globalgamemanagers" || s=="resources.assets" ||
            (s.StartsWith("level") && s.Length>5 && s.Substring(5).All(char.IsDigit)) ||
            s.EndsWith(".assets.ress") || s=="icudtl.dat" || s=="snapshot_blob.bin" || s=="v8_context_snapshot.bin";
    }
    internal sealed class Result {
        internal int Count,Existing,Skipped,Failed,Other;
        internal string First;
        internal long Saved;
        internal void Fail(string msg) {
            Interlocked.Increment(ref Failed);
            Interlocked.CompareExchange(ref First,msg,null);
        }
        internal string Describe(bool undo) {
            return (undo?"解除 LZX":"LZX 静态资源")+"  "+Count+" 项 · 已压缩 "+Existing+
              " · 跳过 "+Skipped+" · 其他压缩 "+Other+" · "+(undo?"占用增加 ":"节省 ")+CompressionRatio.Format(Math.Abs(Saved))+
              (Failed>0?" · 未处理 "+Failed+" 项："+First:"");
        }
    }
    static string Hash(Stream stream){
        using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(stream));
    }
    static string Hash(string file){
        using(var s=File.Open(file,FileMode.Open,FileAccess.Read,FileShare.Read))return Hash(s);
    }
    static bool Blocked(FileInfo f){
        return (f.Attributes&(FileAttributes.ReadOnly|FileAttributes.Encrypted|FileAttributes.ReparsePoint|
            FileAttributes.Offline|FileAttributes.Temporary))!=0;
    }
    static void Pack(FileInfo f,Result r,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        try {
            f.Refresh();
            if(Blocked(f)){Interlocked.Increment(ref r.Skipped);return;}
            int state=State(f.FullName);
            if(state<0)throw new IOException("无法查询 WOF 状态");
            if(state==1){Interlocked.Increment(ref r.Existing);return;}
            if(state==2 || (f.Attributes&(FileAttributes.Compressed|FileAttributes.SparseFile))!=0){
                Interlocked.Increment(ref r.Other);return;
            }
            long before=GodotSpace.Actual(f.FullName);
            string digest;int hr;
            using(var file=f.Open(FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                if(!Single(file)){Interlocked.Increment(ref r.Skipped);return;}
                digest=Hash(file);
                token.ThrowIfCancellationRequested();
                hr=Set(file);
            }
            if(hr==unchecked((int)0x80070158)){ // ERROR_COMPRESSION_NOT_BENEFICIAL
                if(Hash(f.FullName)!=digest)throw new InvalidDataException("跳过后摘要不一致："+f.Name);
                Interlocked.Increment(ref r.Skipped);return;
            }
            if(hr<0)throw new IOException("WOF 0x"+hr.ToString("X8"));
            if(Hash(f.FullName)!=digest)throw new InvalidDataException("LZX 摘要不一致："+f.Name);
            if(State(f.FullName)!=1){Interlocked.Increment(ref r.Skipped);return;}
            Interlocked.Increment(ref r.Count);
            Interlocked.Add(ref r.Saved,before-GodotSpace.Actual(f.FullName));
        }catch(IOException ex){r.Fail(f.Name+" "+ex.Message);}
         catch(UnauthorizedAccessException ex){r.Fail(f.Name+" "+ex.Message);}
    }
    sealed class Target {
        internal string Path,Sum;
        internal long Size;
    }
    static void Expand(List<Target> chunk,Result result,CancellationToken token) {
        if(chunk.Count==0)return;
        token.ThrowIfCancellationRequested();
        // Pass exact files only, no recursive switch, no shell or wildcards.
        var args="/U /EXE /I /Q "+String.Join(" ",chunk.Select(x=>"\""+x.Path+"\""));
        var info=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"compact.exe"),args) {
            UseShellExecute=false,CreateNoWindow=true,WorkingDirectory=Environment.SystemDirectory
        };
        using(var p=Process.Start(info))p.WaitForExit();
        foreach(var item in chunk){
            try{
                if(State(item.Path)!=0){result.Fail(Path.GetFileName(item.Path)+" 未解除");continue;}
                if(Hash(item.Path)!=item.Sum)throw new InvalidDataException("解除后摘要不一致："+item.Path);
                result.Count++;
                result.Saved+=item.Size-GodotSpace.Actual(item.Path);
            }catch(IOException ex){result.Fail(ex.Message);}
             catch(UnauthorizedAccessException ex){result.Fail(ex.Message);}
        }
        chunk.Clear();
    }
    // Narrow scope, intersected with Walk's regular static-file rules.
    static readonly HashSet<string> mediaExtensions=new HashSet<string>(
        (".ogg .ogg_ .rpgmvo .rpgmvm .m4a .m4a_ .mp3 .wav .opus .flac .wem .mpg .mpeg .ogv .webm .mp4 .mkv .avi .wmv .bk2 "+
         ".resource .bank .bnk .bundle .unity3d .rbpack .pac .pck .xp3 .pak .rgssad .rgss2a .rgss3a .rpa .rvf .rvg").Split(' '),StringComparer.OrdinalIgnoreCase);
    internal static Result ApplyMedia(string root,CancellationToken token,bool undo) {
        return ApplyCore(root,token,undo,true);
    }
    internal static Result Apply(string root,CancellationToken token,bool undo) {
        return ApplyCore(root,token,undo,false);
    }
    static Result ApplyCore(string root,CancellationToken token,bool undo,bool mediaOnly) {
        var result=new Result();
        var dir=new DirectoryInfo(root);
        var drive=new DriveInfo(dir.Root.FullName);
        if(drive.DriveFormat!="NTFS")throw new IOException("LZX 需要 NTFS 卷。");
        token.ThrowIfCancellationRequested();
        if(!undo){
            var options=new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=token};
            var files=Walk(dir,token,true);
            if(mediaOnly)files=files.Where(f=>mediaExtensions.Contains(f.Extension));
            Parallel.ForEach(files,options,f=>Pack(f,result,token));
        }else{
            // Include files compressed by older releases, even if no longer eligible.
            var chunk=new List<Target>();int length=0;
            foreach(var f in Walk(dir,token,mediaOnly)){
                if(mediaOnly && !mediaExtensions.Contains(f.Extension))continue;
                try {
                    if((f.Attributes&FileAttributes.Compressed)!=0)continue;
                    if(f.Length==0)continue;
                    int state=State(f.FullName);
                    if(state<0)throw new IOException("无法查询 WOF 状态");
                    if(state!=1)continue;
                    if(Blocked(f))throw new IOException("文件只读或已被占用");
                    if(length+f.FullName.Length>6000||chunk.Count>=48){Expand(chunk,result,token);length=0;}
                    using(var stream=f.Open(FileMode.Open,FileAccess.Read,FileShare.Read)){
                        if(!Single(stream)){result.Skipped++;continue;}
                        chunk.Add(new Target{Path=f.FullName,Sum=Hash(stream),Size=GodotSpace.Actual(f.FullName)});
                        length+=f.FullName.Length+3;
                    }
                }catch(IOException ex){result.Fail(f.Name+" "+ex.Message);}
                 catch(UnauthorizedAccessException ex){result.Fail(f.Name+" "+ex.Message);}
            }
            Expand(chunk,result,token);
        }
        return result;
    }
}
