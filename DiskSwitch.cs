using System;
using System.IO;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

internal static partial class DiskLayer {
    // Kind: -2 unknown, -1 ordinary, 0..3 FILE_PROVIDER algorithms, 4 NTFS.
    const int Plain=-1, Native=4, LzxMode=1;
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle file,uint code,IntPtr input,int size,
        IntPtr output,int capacity,out int returned,IntPtr overlapped);
    static int Kind(FileInfo f) {
        if((f.Attributes&FileAttributes.Compressed)!=0)return Native;
        uint provider,len=8; int ext;Info v;
        int hr=WofIsExternalFile(f.FullName,out ext,out provider,out v,ref len);
        if(hr<0)return -2;
        if(ext==0)return Plain;
        return provider==2 && len>=4 && len<=8 && v.Algorithm<=3 ? (int)v.Algorithm : -2;
    }
    internal sealed class Candidate {
        internal FileInfo File;
        internal int Old;
        internal long Length,Stamp;
    }
    internal sealed class Preview {
        internal readonly List<Candidate> Rows=new List<Candidate>();
        internal string Root;
        internal bool Lzx,Media;
        internal int NtfsCount,LzxCount,Xpress,Outside,Unavailable;
        internal int Compressed { get { return NtfsCount+LzxCount+Xpress; } }
        internal string Notice(){
            var name=Lzx?"LZX":"NTFS";
            string text="本次范围："+(Media?"仅影音和资源包":Lzx?"静态资源（跳过存档、日志、配置和缓存等常写文件）":"游戏文件")+"，候选 "+Rows.Count+" 项。";
            if(Compressed>0){
                text+="\r\n\r\n检测到已有 Windows 原生压缩："+(NtfsCount>0?" NTFS "+NtfsCount+" 项":"")+
                    (LzxCount>0?" LZX "+LzxCount+" 项":"")+(Xpress>0?" XPRESS "+Xpress+" 项":"")+"。";
                if(Compressed>Outside)
                    text+="\r\n确认后会逐个自动解除范围内的旧压缩，再用 "+name+" 重新压缩（包括已是 "+name+" 的文件）。";
                if(Outside>0)text+="\r\n其中 "+Outside+" 项不在处理范围或不可用，保留原压缩。";
                if(Compressed>Outside)text+="\r\n请预留临时解压空间。无收益或切换失败时将尝试恢复该文件的原压缩。";
            }
            if(Unavailable>0)text+="\r\n另有 "+Unavailable+" 项无法安全处理，将跳过。";
            return text;
        }
    }
    static bool InScope(FileInfo f,string root,bool lzx,bool media,bool checkLinks) {
        if(lzx && (!StaticFile(f) || (media && !mediaExtensions.Contains(f.Extension))))return false;
        if(!lzx && !checkLinks)return true;
        for(var dir=f.Directory;dir!=null;dir=dir.Parent) {
            if(checkLinks && (dir.Attributes&FileAttributes.ReparsePoint)!=0)return false;
            if(String.Equals(dir.FullName,root,StringComparison.OrdinalIgnoreCase))return true;
            if(lzx && Mutable(dir.Name))return false;
        }
        return false;
    }
    internal static Preview Inspect(string root,bool lzx,bool media,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if(media && !lzx)throw new ArgumentException("仅影音范围只支持 LZX");
        var dir=new DirectoryInfo(root);
        if(new DriveInfo(dir.Root.FullName).DriveFormat!="NTFS" || (!lzx && !NtfsCompression.Supported(dir.Root.FullName)))
            throw new IOException("当前卷不支持所选的磁盘压缩方式。");
        var p=new Preview{Root=dir.FullName,Lzx=lzx,Media=media};
        foreach(var f in Walk(dir,token,false)){
            if(f.Length==0)continue;
            int mode=Kind(f);
            if(mode==Native)p.NtfsCount++;
            else if(mode==LzxMode)p.LzxCount++;
            else if(mode>=0)p.Xpress++;
            bool scope=InScope(f,p.Root,lzx,media,false);
            if(!scope || mode<Plain || Blocked(f) || (mode==Plain && (f.Attributes&FileAttributes.SparseFile)!=0)){
                if(mode>=0)p.Outside++;
                else if(scope)p.Unavailable++;
                continue;
            }
            p.Rows.Add(new Candidate{File=f,Old=mode,Length=f.Length,Stamp=f.LastWriteTimeUtc.Ticks});
        }
        return p;
    }
    internal sealed class Switched {
        internal int Count,Repacked,Skipped,Restored,Failed;
        internal long Saved;
        internal string First;
        internal string Describe(bool lzx){
            return (lzx?"LZX":"NTFS")+" 已压缩 "+Count+" 项（含重新压缩 "+Repacked+" 项） · 跳过 "+Skipped+
               " · 恢复原压缩 "+Restored+" · "+(Saved<0?"占用增加 ":"节省 ")+CompressionRatio.Format(Math.Abs(Saved))+
               (Failed>0?" · 失败 "+Failed+" 项："+First:"");
        }
    }
    static void RemoveMode(FileStream stream,int from){
        if(from==Plain)return;
        if(from==Native){NtfsCompression.Toggle(stream,false);return;}
        int returned;
        // FSCTL_DELETE_EXTERNAL_BACKING, only after checking FILE_PROVIDER.
        if(!DeviceIoControl(stream.SafeFileHandle,0x90314,IntPtr.Zero,0,IntPtr.Zero,0,out returned,IntPtr.Zero)){
            int error=Marshal.GetLastWin32Error();
            // Windows can materialize a WOF file on opening for write.
            if(error==342 && State(stream.Name)==0)return;
            throw new IOException("解除 WOF 失败，Windows "+error);
        }
    }
    static bool ApplyMode(FileStream stream,int mode){
        if(mode==Native){NtfsCompression.Toggle(stream,true);return true;}
        if(mode==Plain)return true;
        var v=new Info{Algorithm=(uint)mode};
        int hr=WofSetFileDataLocation(stream.SafeFileHandle,2,ref v,8);
        if(hr==unchecked((int)0x80070158))return false;
        if(hr<0)throw new IOException("WOF 0x"+hr.ToString("X8"));
        return true;
    }
    static void RestoreMode(FileInfo f,int old,string digest,Switched r){
        f.Refresh();
        if(Blocked(f))throw new IOException("文件状态已变化");
        int mode=Kind(f);
        if(mode==old)return;
        if(mode<Plain)throw new IOException("无法复核文件压缩类型");
        using(var stream=f.Open(FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
            if(!Single(stream) || Hash(stream)!=digest)throw new IOException("文件已变化");
            RemoveMode(stream,mode);
            if(!ApplyMode(stream,old))throw new IOException("恢复时系统报告无收益");
        }
        f.Refresh();
        if(Kind(f)!=old || Hash(f.FullName)!=digest)throw new IOException("原压缩复核失败");
        if(old>=0)Interlocked.Increment(ref r.Restored);
    }
    static void ConvertOne(Preview p,Candidate item,Switched r,CancellationToken token) {
        var f=item.File;
        int old=item.Old,target=p.Lzx?LzxMode:Native;
        try{
            f.Refresh();
            if(!f.Exists || Blocked(f) || f.Length!=item.Length || f.LastWriteTimeUtc.Ticks!=item.Stamp ||
               !InScope(f,p.Root,p.Lzx,p.Media,true) || Kind(f)!=old ||
               (old==Plain && (f.Attributes&FileAttributes.SparseFile)!=0)){
                Interlocked.Increment(ref r.Skipped);return;
            }
            string digest=null;
            long before=GodotSpace.Actual(f.FullName);
            bool attempted=false,benefit;
            try{
                using(var read=f.Open(FileMode.Open,FileAccess.Read,FileShare.ReadWrite)){
                    if(!Single(read)){Interlocked.Increment(ref r.Skipped);return;}
                    digest=Hash(read);
                    token.ThrowIfCancellationRequested();
                    using(var stream=f.Open(FileMode.Open,FileAccess.ReadWrite,FileShare.Read)){
                        attempted=true;
                        if(!Single(stream))throw new IOException("链接数变化");
                        RemoveMode(stream,old);
                        benefit=ApplyMode(stream,target);
                    }
                }
                f.Refresh();
                if(Hash(f.FullName)!=digest)throw new IOException("内容摘要不一致");
                if(benefit && Kind(f)!=target)throw new IOException("目标压缩状态未生效");
            } catch(Exception ex) {
                if(attempted){
                    try{RestoreMode(f,old,digest,r);}
                    catch(Exception restore){throw new IOException(ex.Message+"；恢复失败："+restore.Message);}
                }
                throw;
            }
            if(!benefit){
                RestoreMode(f,old,digest,r);
                Interlocked.Increment(ref r.Skipped);return;
            }
            Interlocked.Add(ref r.Saved,before-GodotSpace.Actual(f.FullName));
            Interlocked.Increment(ref r.Count);
            if(old>=0)Interlocked.Increment(ref r.Repacked);
        }catch(OperationCanceledException){throw;}
         catch(Exception ex){
            Interlocked.Increment(ref r.Failed);
            Interlocked.CompareExchange(ref r.First,f.Name+" "+ex.Message,null);
        }
    }
    internal static Switched Execute(Preview p,CancellationToken token){
        token.ThrowIfCancellationRequested();
        var r=new Switched{Skipped=p.Unavailable};
        Parallel.ForEach(p.Rows,new ParallelOptions{MaxDegreeOfParallelism=3,CancellationToken=token},
                         row=>ConvertOne(p,row,r,token));
        return r;
    }
}
