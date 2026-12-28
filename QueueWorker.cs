using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using Microsoft.Win32.SafeHandles;

// Only the worker waiting for our JSON input and its descendants enter this job.
// Never kill games, the launcher, runtime verification or unrelated Python processes.
internal sealed class WorkerGroup : IDisposable {
    [DllImport("kernel32.dll",SetLastError=true)] static extern SafeFileHandle CreateJobObject(IntPtr attributes,string name);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool AssignProcessToJobObject(SafeFileHandle job,IntPtr process);
    [DllImport("kernel32.dll",SetLastError=true)] static extern bool TerminateJobObject(SafeFileHandle job,uint code);
    readonly SafeFileHandle handle;
    readonly Process child;
    internal WorkerGroup(Process process) {
        child=process;
        handle=CreateJobObject(IntPtr.Zero,null);
        if(handle.IsInvalid || !AssignProcessToJobObject(handle,process.Handle)) {
            int code=Marshal.GetLastWin32Error();handle.Dispose();
            if(!process.HasExited)process.Kill();
            throw new Win32Exception(code,"无法隔离压缩进程，已停止任务："+new Win32Exception(code).Message);
        }
    }
    internal void Stop() {
        if(!TerminateJobObject(handle,1223)) {
            try {if(!child.HasExited)child.Kill();} catch(InvalidOperationException){} catch(Win32Exception){}
        }
    }
    public void Dispose(){handle.Dispose();}
}

public partial class Library {
    // Immutable for an entire batch, including the items that have not started yet.
    static string UnityLabelFor(int option) {return Presets.Unity[option%2];}
    // Register engine support here, independently of the NTFS fallback policy.
    internal enum CompressionSupport { Unavailable, Available, Disabled, AlreadyPacked }
    static CompressionSupport SupportFor(Game game,bool bundles) {
        if(game.kind=="UnityFS")return bundles?CompressionSupport.Available:CompressionSupport.Disabled;
        if(game.kind!="原版")return CompressionSupport.AlreadyPacked;
        if(game.ExperimentalDelta)return CompressionSupport.Unavailable;
        if(game.engine=="Unity" || game.engine=="Kirikiri" || game.IsRgss || game.engine=="MV" || game.engine=="MZ")
            return CompressionSupport.Available;
        return CompressionSupport.Unavailable;
    }
    internal struct CompressionPlan {
        internal readonly bool Engine, Ntfs;
        internal CompressionPlan(CompressionSupport support,string mode,bool raw) {
            Engine=!raw && support==CompressionSupport.Available;
            Ntfs=!raw && (mode=="on" || (mode=="auto" && support==CompressionSupport.Unavailable));
        }
    }
    CompressionPlan PlanFor(Game game) {
        if(activeBatch!=null)return activeBatch.PlanFor(game);
        return new CompressionPlan(SupportFor(game,storage.withBundles || unityDiff.Checked),storage.ntfs,false);
    }
    bool CanProcess(Game game) {
        var plan=PlanFor(game);
        return !game.ExperimentalDelta || plan.Engine || plan.Ntfs;
    }
    static bool CanEnableCompression(Game game) {
        if(game.Shared)return false;
        // Original Unity players may ship a main container without a DCTool receipt.
        if(game.kind=="UnityFS")return game.OriginalBytes==0 && !game.Has("_pack_info.json");
        // A previous NTFS fallback must not hide a newly registered compressor.
        var support=SupportFor(game,true);
        return support==CompressionSupport.Available ||
               (support==CompressionSupport.Unavailable && !game.NtfsEnabled);
    }

    Game ReadCompressionSource(Game game) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || !File.Exists(game.exe) ||
           Linked(game.exe) || !Paths.Equals(LibraryEntry(game.Root),game.exe))
            throw new IOException("游戏入口已变化或正在使用，请刷新游戏库后重试。");
        var current=Game.Read(game.exe,game.name);
        if(!CanEnableCompression(current))throw new IOException("当前游戏已处理，请重新选择。");
        return current;
    }

    async void ReleaseNtfs() {
        var game=list.SelectedItem as Game;
        if(game==null || !game.NtfsEnabled || busy || launching!=0)return;
        if(MessageBox.Show(this,"解除《"+game.Title+"》的 NTFS 压缩？文件会占用更多磁盘空间，请先关闭游戏。",
           "解除 NTFS",MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
        try { await ReleaseNtfsFor(game); }
        catch(OperationCanceledException) {Append("已停止解除 NTFS，可再次点击继续。");}
        catch(Exception ex) {Error("解除 NTFS 失败："+ex.Message);}
    }

    internal async Task ReleaseNtfsFor(Game game) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || !File.Exists(game.exe) || Linked(game.exe)
            || !Paths.Equals(LibraryEntry(game.Root),game.exe) || !Game.Read(game.exe).NtfsEnabled)
            throw new IOException("游戏状态已变化，请刷新后重试。");
        running=new CancellationTokenSource();
        restoring=busy=compressingFiles=true;
        try {
            ShowSelection();
            var token=running.Token;
            Append("正在解除 NTFS 压缩  "+game.Title);
            var result=await Task.Run(()=>NtfsCompression.Apply(game.Root,token,game.exe),token);
            if(result.Skip!=null || result.Failed!=0)throw new IOException(result.Skip??(result.Failed+" 个文件未能解压，可再次点击继续。"));
            long original,packed;
            CompressionRatio.Read(game.Root,out original,out packed);
            if(original>0)File.Delete(Path.Combine(game.Root,".diffcut-size.txt"));
            Append("已解除 NTFS 压缩  "+result.Count+" 个文件");
        } finally {
            running.Dispose();running=null;
            compressingFiles=restoring=busy=false;
            RefreshLibrary();ShowSelection();
        }
    }

    async void EnableCompression() {
        var game=list.SelectedItem as Game;
        if(game==null || busy || launching!=0)return;
        try {
            await CompressLibraryGame(game,message=>MessageBox.Show(this,message,"启用压缩",
                MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)==DialogResult.OK);
        } catch(OperationCanceledException) { Append("已中断压缩。"); }
          catch(Exception ex) { Error("启用压缩失败："+ex.Message); }
    }

    internal async Task CompressLibraryGame(Game selected,Func<string,bool> confirm) {
        var game=ReadCompressionSource(selected);
        var support=SupportFor(game,storage.withBundles || storage.unityDiff);
        if(support==CompressionSupport.Disabled || support==CompressionSupport.AlreadyPacked)
            throw new IOException("当前压缩方案未启用。请检查压缩参数，已有容器也可以使用「重打包」。");
        bool fallback=support==CompressionSupport.Unavailable;
        string message;
        if(fallback) {
            message="未匹配到专用压缩算法，将对当前库内文件启用 Windows 原生 NTFS 压缩，无需另存副本。"
                +"\r\n已压缩的资源通常收益较小。中断后，已处理的文件保留压缩属性。"
                +(storage.ntfs=="off"?"\r\n全局 NTFS 压缩已关闭，确认后仅对本游戏启用。":"");
        } else {
            message="已匹配 "+game.engine+" 压缩方案，将使用已保存的设置生成新副本，保留当前游戏和存档。";
            if(game.engine=="Unity") {
                message+="\r\n"+Presets.Unity[game.UnityPacked?storage.unity%2:storage.unity]+(storage.unityDiff?" · 图片差分":"");
                if(storage.unity>1 && !storage.unityDiff && !game.UnityPacked)message+="\r\nCrunch 会有损重编码纹理，无法恢复原画质。";
            } else if(game.engine=="MV" || game.engine=="MZ") {
                message+="\r\n"+DistributionWarning+"\r\n"+RpgCompressionWarning();
            }
            if(storage.ntfs=="on")message+="\r\n新副本还将应用 NTFS 压缩。";
        }
        if(!confirm("《"+game.Title+"》\r\n\r\n"+message+"\r\n\r\n请先关闭游戏。继续？"))return;
        var current=ReadCompressionSource(game);
        if(current.kind!=game.kind || current.engine!=game.engine)
            throw new IOException("游戏类型已变化，请重新检测。");
        running=new CancellationTokenSource();
        restoring=busy=true;
        compressingFiles=fallback;
        try {
            ShowSelection();
            var token=running.Token;
            if(fallback) {
                Append("未匹配到专用算法，正在启用 NTFS 压缩  "+game.Title);
                var logical=await Task.Run(()=>CompressionRatio.TryMeasure(game.Root,token),token);
                var result=await Task.Run(()=>NtfsCompression.Apply(game.Root,token),token);
                Append(result.Describe());
                token.ThrowIfCancellationRequested();
                if(result.Skip==null && result.Failed==0 && result.Count+result.Existing>0 && logical>0)
                    CompressionRatio.Save(game.Root,logical,Math.Max(1,logical-result.Saved));
            } else {
                Append("启用压缩  "+game.Title+"  ·  "+game.engine);
                await ProcessGame(game,false,false,new Batch(this,token,false,fromLibrary:true));
            }
        } finally {
            running.Dispose();running=null;
            compressingFiles=restoring=busy=false;
            RefreshLibrary();ShowSelection();
        }
    }
    Batch activeBatch;
    sealed class Batch {
        internal string UnityLabel {get{return UnityLabelFor(Codec);}}
        internal readonly string ImageFormat;
        internal readonly bool ImageReencode;
        internal readonly string Video, VideoPreset;
        internal readonly int VideoCrf;
        internal readonly int Codec, Quality, Threads, Level, Workers, DeltaMode, WebP, WebPMethod, WebPQuality, Audio;
        internal readonly bool Repack, Shared, UnityDiff, WithBundles, RgssDelta, Raw;
        internal readonly int KiriWorkers,KiriLevel;
        internal readonly bool KiriDelta,KiriPimg;
        internal readonly string Ntfs;
        internal readonly CancellationToken Token;
        internal CompressionPlan PlanFor(Game game) {
            var support=Repack?CompressionSupport.Available:SupportFor(game,WithBundles);
            return new CompressionPlan(support,Ntfs,Raw);
        }
        internal Batch(Library ui,CancellationToken token,bool raw,StoragePaths repack=null,bool fromLibrary=false) {
            Raw=raw;Repack=repack!=null;Ntfs=storage.ntfs;
            var options=repack??storage;
            Codec=Repack || fromLibrary?options.unity:ui.codec.SelectedIndex;
            Quality=options.quality;Threads=options.threads;
            UnityDiff=Repack || fromLibrary?options.unityDiff:ui.unityDiff.Checked;
            WithBundles=options.withBundles || UnityDiff;RgssDelta=storage.rgssDelta;
            KiriWorkers=storage.kiriWorkers;KiriLevel=storage.kiriHigh?storage.kiriLevel:0;
            KiriDelta=storage.kiriDelta;KiriPimg=storage.kiriPimg;
            Video=storage.videoEnabled?storage.videoCodec:null;
            VideoPreset=storage.VideoPreset; VideoCrf=storage.VideoCrf;
            Audio=storage.audioEnabled?storage.AudioProfile:0;
            ImageFormat=storage.imageFormat;ImageReencode=storage.imageReencode;
            DeltaMode=storage.deltaMode;WebP=storage.webp;WebPMethod=storage.webpMethod;WebPQuality=storage.webpQuality;
            Level=fromLibrary?storage.level:Presets.Levels[ui.rpg.SelectedIndex];Workers=storage.workers;Shared=fromLibrary?storage.share:ui.share.Checked;Token=token;
        }
    }
    CancellationTokenSource running;
    Button stop;
    bool restoring, compressingFiles;
    void Interrupt() {
        if(running==null || running.IsCancellationRequested)return;
        stop.Enabled=false;stop.Text="正在中断…";
        Append(compressingFiles?"正在停止 NTFS 操作，已处理的文件保留当前状态…":"正在停止本批任务，清理未完成的副本…");
        running.Cancel();
    }
    static void CopyTree(string source,string dest,CancellationToken token,byte[] buffer) {
        token.ThrowIfCancellationRequested();
        if(Linked(source))throw new IOException("不支持链接目录："+source);
        Directory.CreateDirectory(dest);
        foreach(var file in Directory.EnumerateFiles(source)) {
            token.ThrowIfCancellationRequested();
            if(Linked(file))throw new IOException("不支持链接文件："+file);
            var outFile=Path.Combine(dest,Path.GetFileName(file));
            using(var input=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read))
            using(var output=new FileStream(outFile,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                int size;
                while((size=input.Read(buffer,0,buffer.Length))>0) {
                    token.ThrowIfCancellationRequested();output.Write(buffer,0,size);
                }
            }
            File.SetLastWriteTimeUtc(outFile,File.GetLastWriteTimeUtc(file));
        }
        foreach(var dir in Directory.EnumerateDirectories(source)) CopyTree(dir,Path.Combine(dest,Path.GetFileName(dir)),token,buffer);
    }
    async Task CleanupStage(string path) {
        for(int retry=0;retry<6;retry++) {
            try {
                await Task.Run(()=>{
                    if(Directory.Exists(path) && !Linked(path))Directory.Delete(path,true);
                });
                return;
            } catch(Exception ex) {
                if(retry==5) {Append("临时目录未清理，请关闭占用后检查："+path+" · "+ex.Message);return;}
            }
            await Task.Delay(100*(retry+1));
        }
    }
}
