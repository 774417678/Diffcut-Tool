using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;

internal sealed partial class LanHost {
    // Windows associates the user's firewall consent with a full executable path.
    // Only this receiver listens. The matching full install owns the cutter assets.
    const string WorkerKey="DIFFCUT_LAN_WORKER_V1";
    internal static string StableReceiver(string source,string home){
        var folder=Path.Combine(home,"Receiver");Directory.CreateDirectory(folder);
        if((File.GetAttributes(folder)&FileAttributes.ReparsePoint)!=0)throw new IOException("接收端目录不能是链接");
        string path=Path.Combine(folder,"Diffcut Tool.exe");
        byte[] bytes=File.ReadAllBytes(source);
        if(File.Exists(path)&&Hash(File.ReadAllBytes(path))==Hash(bytes))return path;
        string temp=Path.Combine(folder,Guid.NewGuid().ToString("N")+".tmp");
        try{
            File.WriteAllBytes(temp,bytes);
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        }finally{File.Delete(temp);}
        return path;
    }
    static string WorkerPath(){
        string exe=Environment.GetEnvironmentVariable(WorkerKey);
        if(String.IsNullOrEmpty(exe))return Application.ExecutablePath;
        if(!Path.IsPathRooted(exe)||!File.Exists(exe)||Hash(File.ReadAllBytes(exe))!=Hash(File.ReadAllBytes(typeof(LanHost).Assembly.Location)))
            throw new IOException("裁剪程序已更新或移动，请关闭接收端并从新目录重新启动");
        return exe;
    }
    static ProcessStartInfo CutStart(string id){
        string exe=WorkerPath();
        var start=new ProcessStartInfo(exe,"--lan-cut "+id){UseShellExecute=false,WorkingDirectory=Path.GetDirectoryName(exe)};
        start.EnvironmentVariables.Remove(WorkerKey);return start;
    }
}
