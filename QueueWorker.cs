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
    sealed class Batch {
        internal readonly int Codec, Quality, Threads, Level, Workers, WebP, WebPMethod, WebPQuality, Audio;
        internal readonly bool Shared, WithBundles, RgssDelta;
        internal readonly CancellationToken Token;
        internal Batch(Library ui,CancellationToken token) {
            Codec=ui.codec.SelectedIndex;Quality=storage.quality;Threads=storage.threads;WithBundles=storage.withBundles;RgssDelta=storage.rgssDelta;
            Audio=storage.audioEnabled?storage.audioQuality:0;
            WebP=storage.webp;WebPMethod=storage.webpMethod;WebPQuality=storage.webpQuality;
            Level=Presets.Levels[ui.rpg.SelectedIndex];Workers=storage.workers;Shared=ui.share.Checked;Token=token;
        }
    }
    CancellationTokenSource running;
    Button stop;
    bool restoring;
    void Interrupt() {
        if(running==null || running.IsCancellationRequested)return;
        stop.Enabled=false;stop.Text="正在中断…";
        Append("正在停止本批任务，清理未完成的副本…");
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
