using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.Win32.SafeHandles;

// Ordinary NTFS compression for private staging trees and explicitly selected library games.
internal static class NtfsCompression {
    const uint SetCompression=0x9c040; // FSCTL_SET_COMPRESSION
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool DeviceIoControl(SafeFileHandle handle,uint code,ref ushort format,int inputSize,
        IntPtr output,int outputSize,out int returned,IntPtr overlapped);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetCompressedFileSizeW(string path,out uint high);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern bool GetDiskFreeSpaceW(string root,out uint sectors,out uint bytes,out uint free,out uint total);

    [StructLayout(LayoutKind.Sequential)]
    struct FileStandardInfo {
        internal long Allocation, Length;
        internal uint Links;
        internal byte DeletePending, Directory;
    }
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandleEx(SafeFileHandle file,int infoClass,out FileStandardInfo info,int size);

    internal static bool Supported(string drive) {
        uint a,b,c,d;
        return GetDiskFreeSpaceW(drive,out a,out b,out c,out d) && a*b>0 && a*b<=4096;
    }
    internal static void Toggle(FileStream stream,bool enable) {
        ushort fmt=(ushort)(enable?1:0);
        int returned;
        if(!DeviceIoControl(stream.SafeFileHandle,SetCompression,ref fmt,2,IntPtr.Zero,0,out returned,IntPtr.Zero))
            throw new IOException((enable?"启用":"解除")+" NTFS 失败，Windows "+Marshal.GetLastWin32Error());
    }
    internal sealed class Result {
        internal int Count,Failed,Existing,Other;
        internal long Saved;
        internal string Skip;
        internal string Describe() {
            if(Skip!=null)return "NTFS 压缩已跳过  ·  "+Skip;
            return "NTFS 压缩  "+Count+" 个文件"+(Existing>0?"  ·  已压缩 "+Existing+" 个":"")+"  ·  预计节省磁盘空间 "+CompressionRatio.Format(Saved)
                +(Other>0?" · 跳过其他压缩 "+Other+" 项":"")+(Failed>0?"  ·  "+Failed+" 个文件无法压缩，保留原样":"");
        }
    }

    static IEnumerable<FileInfo> Files(DirectoryInfo folder,CancellationToken token) {
        foreach(var entry in folder.EnumerateFileSystemInfos()) {
            token.ThrowIfCancellationRequested();
            if((entry.Attributes & FileAttributes.ReparsePoint)!=0 || entry.Name==".delta-user"
                || entry.Name==".rvf-user" || entry.Name==".diffcut-size.txt")continue;
            var child=entry as DirectoryInfo;
            if(child==null)yield return (FileInfo)entry;
            else foreach(var file in Files(child,token))yield return file;
        }
    }

    static void Compress(FileInfo file,long cluster,Result result,bool release) {
        try {
            long size=file.Length;
            bool compressedFile=(file.Attributes & FileAttributes.Compressed)!=0;
            if(release && !compressedFile)return;
            if(!release && (size==0 || (file.Attributes & (FileAttributes.Encrypted|FileAttributes.SparseFile))!=0))return;
            if(!release && !compressedFile && DiskLayer.State(file.FullName)>0){
                Interlocked.Increment(ref result.Other);return;
            }
            if(!release && compressedFile) {
                // Include files from a previous interrupted run in the size receipt.
                Interlocked.Increment(ref result.Existing);
            } else {
                using(var stream=file.Open(FileMode.Open,FileAccess.ReadWrite,FileShare.Read)) {
                    ushort format=(ushort)(release?0:1); // NONE / DEFAULT
                    int returned;
                    FileStandardInfo info;
                    if(!GetFileInformationByHandleEx(stream.SafeFileHandle,1,out info,Marshal.SizeOf(typeof(FileStandardInfo)))
                       || info.Links!=1 || !DeviceIoControl(stream.SafeFileHandle,SetCompression,ref format,2,
                                                           IntPtr.Zero,0,out returned,IntPtr.Zero)) {
                        Interlocked.Increment(ref result.Failed);
                        return;
                    }
                }
                Interlocked.Increment(ref result.Count);
                if(release)return;
            }
            uint high;
            var path=file.FullName;
            uint low=GetCompressedFileSizeW(path.StartsWith(@"\\?\",StringComparison.Ordinal)?path:@"\\?\"+path,out high);
            if(low==uint.MaxValue && Marshal.GetLastWin32Error()!=0)return;
            long compressed=((long)high<<32)|low;
            long saved=((size+cluster-1)/cluster-(compressed+cluster-1)/cluster)*cluster;
            if(saved>0)Interlocked.Add(ref result.Saved,Math.Min(saved,size));
        } catch(IOException) { Interlocked.Increment(ref result.Failed); }
          catch(UnauthorizedAccessException) { Interlocked.Increment(ref result.Failed); }
    }

    internal static Result Apply(string root,CancellationToken token,string releaseEntry=null) {
        token.ThrowIfCancellationRequested();
        var result=new Result();
        try {
            var drive=new DriveInfo(Path.GetPathRoot(root));
            uint sectors,bytes,free,total;
            if(drive.DriveFormat!="NTFS" || !GetDiskFreeSpaceW(drive.Name,out sectors,out bytes,out free,out total)
                || sectors*bytes==0 || sectors*bytes>4096) {
                result.Skip="当前磁盘不支持 NTFS 压缩，保留游戏副本。";
                return result;
            }
            var options=new ParallelOptions {CancellationToken=token,MaxDegreeOfParallelism=4};
            // Leave the compressed entry detectable until every other file has succeeded.
            var entry=releaseEntry==null?null:new FileInfo(releaseEntry);
            Parallel.ForEach(Files(new DirectoryInfo(root),token),options,file=>{
                if(entry==null || !String.Equals(file.FullName,entry.FullName,StringComparison.OrdinalIgnoreCase))
                    Compress(file,sectors*bytes,result,entry!=null);
            });
            token.ThrowIfCancellationRequested();
            if(entry!=null)Compress(entry,sectors*bytes,result,true);
        } catch(IOException ex) { result.Skip=ex.Message; }
          catch(UnauthorizedAccessException ex) { result.Skip=ex.Message; }
        return result;
    }
}
