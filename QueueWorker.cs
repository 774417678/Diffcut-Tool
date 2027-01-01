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
    sealed class GodotMedia {
        internal readonly string Video;
        internal readonly bool Audio;
        internal readonly int Rate,Quality,Preset,Crf,LossyQuality;
        internal GodotMedia(StoragePaths cfg) {
            Video=cfg.godotVideo;Audio=cfg.godotAudioEnabled;
            LossyQuality=cfg.godotLossy?cfg.godotLossyQuality:0;
            Rate=cfg.godotCustomRate?cfg.godotOpusRate:32;
            Quality=cfg.godotCustomQuality?cfg.godotTheoraQuality:6;
            Preset=cfg.godotCustomPreset?cfg.godotAv1Preset:8;
            Crf=cfg.godotCustomCrf?cfg.godotAv1Crf:35;
        }
        internal bool Enabled { get {return Audio || Video!="keep";} }
        internal string Label(bool cut,bool webp,bool details=false) {
            var list=new System.Collections.Generic.List<string>();
            if(cut)list.Add("PCK 去重");
            if(webp && LossyQuality>0)list.Add("WebP 按原图分流（无损 / 有损 Q"+LossyQuality+"）");
            else if(webp)list.Add("无损 WebP");
            else if(LossyQuality>0)list.Add("有损 WebP Q"+LossyQuality);
            if(Video=="av1")list.Add(details?"AV1 Preset "+Preset+" CRF "+Crf:"AV1");
            if(Video=="inter")list.Add("Theora 帧间 Q"+Quality);
            if(Audio)list.Add(details?"Opus 配音 "+Rate+" kbps":"Opus");
            return String.Join(" + ",list);
        }
        internal void Apply(System.Collections.Generic.Dictionary<string,object> cfg) {
            if(!cfg.ContainsKey("audio"))cfg["audio"]=Audio;
            if(!cfg.ContainsKey("opus_rate"))cfg["opus_rate"]=Rate;
            if(!cfg.ContainsKey("video_mode"))cfg["video_mode"]=Video;
            if(!cfg.ContainsKey("quality"))cfg["quality"]=Quality;
            if(!cfg.ContainsKey("av1_preset"))cfg["av1_preset"]=Preset;
            if(!cfg.ContainsKey("av1_crf"))cfg["av1_crf"]=Crf;
        }
    }
    static bool GodotEnabled {get{return storage.godotLossy || storage.lzx || storage.godotDiffcut || storage.godotWebpEnabled || storage.godotAudioEnabled || storage.godotVideo!="keep";}}
    static CompressionSupport SupportFor(Game game,bool bundles,bool godotEnabled,bool rpgDiffcut) {
        if(game.engine=="Godot" && game.kind=="原版" && !godotEnabled)return CompressionSupport.Disabled;
        if(game.kind=="UnityFS")return bundles?CompressionSupport.Available:CompressionSupport.Disabled;
        if(game.kind!="原版")return CompressionSupport.AlreadyPacked;
        if(game.ExperimentalDelta && !rpgDiffcut)return CompressionSupport.Unavailable;
        if(game.IsRgss && (String.IsNullOrEmpty(game.exe) || !File.Exists(Path.Combine(game.Root,"Game.ini"))))return CompressionSupport.Unavailable;
        if(game.engine=="Godot" || game.engine=="Unity" || game.engine=="Kirikiri" || game.IsRgss || game.engine=="MV" || game.engine=="MZ")
            return CompressionSupport.Available;
        return CompressionSupport.Unavailable;
    }
    internal struct CompressionPlan {
        internal readonly bool Engine, Ntfs, Lzx;
        internal CompressionPlan(CompressionSupport support,string mode,bool raw,bool lzx=false) {
            Engine=!raw && support==CompressionSupport.Available;
            Lzx=!raw && lzx;
            Ntfs=!raw && !Lzx && (mode=="on" || (mode=="auto" && support==CompressionSupport.Unavailable));
        }
    }
    CompressionPlan PlanFor(Game game) {
        if(activeBatch!=null)return activeBatch.PlanFor(game);
        return new CompressionPlan(SupportFor(game,storage.withBundles || unityDiff.Checked,GodotEnabled,storage.rpgDiffcut),storage.ntfs,false,storage.lzx);
    }
    bool CanProcess(Game game) {
        var plan=PlanFor(game);
        return !game.ExperimentalDelta || plan.Engine || plan.Ntfs || plan.Lzx;
    }
    static bool CanEnableCompression(Game game) {
        if(game.Shared)return false;
        // Original Unity players may ship a main container without a DCTool receipt.
        if(game.kind=="UnityFS")return game.OriginalBytes==0 && !game.Has("_pack_info.json");
        // A previous NTFS fallback must not hide a newly registered compressor.
        var support=SupportFor(game,true,GodotEnabled,storage.rpgDiffcut);
        return support==CompressionSupport.Available ||
               (support==CompressionSupport.Unavailable && !game.NtfsEnabled && !storage.lzx);
    }

    Game ReadCompressionSource(Game game) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || !File.Exists(game.exe) ||
           Linked(game.exe) || !Paths.Equals(LibraryEntry(game.Root),game.exe))
            throw new IOException("游戏入口已变化或正在使用，请刷新游戏库后重试。");
        var current=Game.Read(game.exe,game.name);
        if(!CanEnableCompression(current))throw new IOException("当前游戏已处理，请重新选择。");
        return current;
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
        var support=SupportFor(game,storage.withBundles || storage.unityDiff,GodotEnabled,storage.rpgDiffcut);
        if(support==CompressionSupport.Disabled || support==CompressionSupport.AlreadyPacked)
            throw new IOException("当前压缩方案未启用。请检查压缩参数，已有容器也可以使用「重打包」。");
        bool fallback=support==CompressionSupport.Unavailable;
        string message;
        DiskLayer.Preview ntfsPreview=null;
        if(fallback) {
            if(inspectingDisk)return;
            inspectingDisk=true;
            try { ntfsPreview=await Task.Run(()=>DiskLayer.Inspect(game.Root,false,false,CancellationToken.None)); }
            finally { inspectingDisk=false; }
            if(busy || launching!=0 || IsDisposed || Disposing)return;
            message="未匹配到专用压缩算法，将对当前库内文件启用 Windows 原生 NTFS 压缩，无需另存副本。"+ "\r\n"+ntfsPreview.Notice()
                +"\r\n已压缩的资源通常收益较小。中断后，已处理的文件保留压缩属性。"
                +(storage.ntfs=="off"?"\r\n全局 NTFS 压缩已关闭，确认后仅对本游戏启用。":"");
        } else {
            message="已匹配 "+game.engine+" 压缩方案，将使用已保存的设置生成新副本，保留当前游戏和存档。";
            if(game.engine=="Godot") {
                var media=new GodotMedia(storage);
                message+="\r\n"+media.Label(storage.godotDiffcut,storage.godotWebpEnabled,true);
                if(media.LossyQuality>0)message+="\r\n兼容的有损贴图将重新编码，画质损失不可逆。";
                if(media.Enabled)message+="\r\n音视频转码有损，未匹配的资源保留原件。";
            } else if(game.engine=="Unity") {
                message+="\r\n"+Presets.Unity[game.UnityPacked?storage.unity%2:storage.unity]+(storage.unityDiff?" · 图片差分":"");
                if(storage.unity>1 && !storage.unityDiff && !game.UnityPacked)message+="\r\nCrunch 会有损重编码纹理，无法恢复原画质。";
            } else if(game.engine=="MV" || game.engine=="MZ") {
                message+="\r\n"+DistributionWarning+"\r\n"+RpgCompressionWarning();
            }
            if(storage.lzx)message+="\r\n新副本的静态资源将应用 LZX 压缩。";
            else if(storage.ntfs=="on")message+="\r\n新副本还将应用 NTFS 压缩。";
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
                var result=await Task.Run(()=>DiskLayer.Execute(ntfsPreview,token),token);
                Append(result.Describe(false));
                token.ThrowIfCancellationRequested();
                if(result.Failed==0 && result.Count>0 && logical>0)
                    CompressionRatio.Save(game.Root,logical,Math.Max(1,await Task.Run(()=>DiskLayer.Measure(game.Root,token).Actual,token)));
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
        internal readonly bool ImageReencode, WebPCompensation;
        internal readonly string Video, VideoPreset;
        internal readonly int VideoCrf;
        internal readonly int Codec, Quality, Threads, Level, Workers, DeltaMode, WebP, WebPMethod, WebPQuality, Audio;
        internal readonly bool Repack, Shared, UnityDiff, WithBundles, RgssDelta, Raw;
        internal readonly int KiriWorkers,KiriLevel;
        internal readonly GodotMedia Media;
        internal readonly int GodotWorkers,GodotMethod,GodotQuality,GodotLossyQuality;
        internal readonly bool GodotShareRuntime,GodotExtraMP3,GodotLossy,Lzx,GodotSkipProject,GodotDelta,GodotWebp,GodotDiffcut,RpgDiffcut;
        internal readonly bool KiriDelta,KiriPimg,KiriAudio,KiriVideo;
        internal readonly string Ntfs;
        internal readonly CancellationToken Token;
        internal CompressionPlan PlanFor(Game game) {
            var support=Repack?CompressionSupport.Available:SupportFor(game,WithBundles,GodotLossy || Lzx || GodotDiffcut || GodotWebp || Media.Enabled,RpgDiffcut);
            return new CompressionPlan(support,Ntfs,Raw,Lzx);
        }
        internal Batch(Library ui,CancellationToken token,bool raw,StoragePaths repack=null,bool fromLibrary=false) {
            var options=repack!=null || fromLibrary ? (repack??storage).WorkerSettings() : ui.VisibleSettings(false);
            Raw=raw;Repack=repack!=null;Ntfs=options.ntfs;
            Codec=options.unity;
            Quality=options.quality;Threads=options.threads;
            UnityDiff=options.unityDiff;
            WithBundles=options.withBundles || UnityDiff;RgssDelta=options.rgssDelta;
            RpgDiffcut=options.rpgDiffcut;GodotDiffcut=options.godotDiffcut;
            Media=new GodotMedia(options);
            GodotShareRuntime=options.godotShareRuntime;GodotExtraMP3=options.godotExtraMP3;GodotLossy=options.godotLossy;Lzx=options.lzx;GodotSkipProject=options.godotSkipProject;GodotDelta=options.godotDelta;
            GodotWorkers=options.godotWorkers;GodotWebp=options.godotWebpEnabled;
            GodotMethod=options.godotWebpMethod;GodotQuality=options.godotWebpQuality;GodotLossyQuality=options.godotLossyQuality;
            KiriWorkers=options.kiriWorkers;KiriLevel=options.kiriHigh?options.kiriLevel:0;
            KiriDelta=options.kiriDelta;KiriPimg=options.kiriPimg;
            KiriAudio=options.kiriAudioEnabled;KiriVideo=options.kiriVideoEnabled;
            Video=options.videoEnabled?options.videoCodec:null;
            VideoPreset=options.VideoPreset; VideoCrf=options.VideoCrf;
            Audio=options.audioEnabled?options.AudioProfile:0;
            ImageFormat=options.imageFormat;ImageReencode=options.imageReencode;WebPCompensation=options.webpCompensation;
            DeltaMode=options.deltaMode;WebP=options.webp;WebPMethod=options.webpMethod;WebPQuality=options.webpQuality;
            Level=options.level;Workers=options.workers;Shared=options.share;Token=token;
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
    static void CopyTree(string source,string dest,CancellationToken token,byte[] buffer,string skipFile=null,System.Collections.Generic.HashSet<string> skipDirs=null) {
        token.ThrowIfCancellationRequested();
        if(Linked(source))throw new IOException("不支持链接目录："+source);
        Directory.CreateDirectory(dest);
        foreach(var file in Directory.EnumerateFiles(source)) {
            token.ThrowIfCancellationRequested();
            if(Linked(file))throw new IOException("不支持链接文件："+file);
            if(skipFile!=null && Paths.Equals(file,skipFile))continue;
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
        foreach(var dir in Directory.EnumerateDirectories(source)) if(skipDirs==null||!skipDirs.Contains(dir)) CopyTree(dir,Path.Combine(dest,Path.GetFileName(dir)),token,buffer);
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
