using System;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Linq;
using System.Drawing;

internal sealed partial class LanHost {
    // Only a single authorized USB device; never replace another reverse mapping.
    const int UsbPort=48428;
    const string Mapping="tcp:48428";
    readonly object usbGate=new object();
    TcpListener usb;
    string adbExe;
    bool usbDisposed;
    readonly Button cable=new Button{Text="USB 直连",Bounds=new Rectangle(168,225,105,40)};
    static string AdbPath(){
        foreach(var p in new[]{Environment.GetEnvironmentVariable("ANDROID_HOME"),Environment.GetEnvironmentVariable("ANDROID_SDK_ROOT"),
            Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Android","Sdk")}){
            if(string.IsNullOrEmpty(p)||!Path.IsPathRooted(p))continue;
            string file=Path.Combine(p,"platform-tools","adb.exe");if(File.Exists(file))return file;
        }
        return null;
    }
    static string CmdAdb(string file,string cmd){
        var psi=new ProcessStartInfo(file,"-d reverse "+cmd){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=true,RedirectStandardError=true,WorkingDirectory=Path.GetDirectoryName(file)};
        using(var p=Process.Start(psi)){
            if(!p.WaitForExit(6500)){try{p.Kill();}catch{}throw new IOException("USB 等待超时");}
            if(p.ExitCode!=0)throw new IOException("请只连接一台已授权 USB 调试的设备，并检查端口 48428 是否空闲。");
            return p.StandardOutput.ReadToEnd();
        }
    }
    bool usbAuto, usbChecking;
    DateTime usbNext;
    async void CheckUsb(){
        if(!usbAuto || usbChecking || usbDisposed || DateTime.UtcNow<usbNext)return;
        string exe=adbExe??AdbPath();if(exe==null)return;
        usbChecking=true;cable.Enabled=false;
        try{
            await Task.Run(()=>{
                lock(usbGate){
                    if(usbDisposed)return;
                    if(usb==null){ToggleUsb(exe);return;}
                    if(!CmdAdb(exe,"--list").Split('\n').Any(line=>line.Trim().EndsWith(" "+Mapping+" "+Mapping)))
                        CmdAdb(exe,"--no-rebind "+Mapping+" "+Mapping);
                }
            });
            if(!panel.IsDisposed)cable.Text="断开 USB";
        }catch(Exception){if(!panel.IsDisposed)cable.Text="USB 待连接";}
        finally{usbChecking=false;usbNext=DateTime.UtcNow.AddSeconds(5);if(!panel.IsDisposed)cable.Enabled=true;}
    }
    void InitUsb(){
        usbAuto=!File.Exists(FileAt("usb-off"));
        timer.Tick+=(s,e)=>CheckUsb();
        panel.Controls.Add(cable);
        cable.Click+=async (sender,e)=>{
            if(active!=0 || pending!=0){MessageBox.Show("请等当前任务结束。");return;}
            string exe=adbExe??AdbPath();
            if(exe==null){
                using(var pick=new OpenFileDialog{Title="选择 Android SDK platform-tools 的 adb.exe",Filter="Android Debug Bridge|adb.exe"}){
                    if(pick.ShowDialog(panel)!=DialogResult.OK)return;exe=pick.FileName;
                }
            }
            usbChecking=true;cable.Enabled=false;
            try{
                bool open=await Task.Run(()=>ToggleUsb(exe));
                usbAuto=open;
                if(open)File.Delete(FileAt("usb-off"));else Save("usb-off",new byte[0]);
                if(!panel.IsDisposed){cable.Text=open?"断开 USB":"USB 直连";state=open?"USB 已连接 · 请在移动端重新查找":"USB 已关闭";}
            }catch(Exception ex){if(!panel.IsDisposed)MessageBox.Show(panel,ex.Message,"DCTool · USB");}
            finally{usbChecking=false;if(!panel.IsDisposed)cable.Enabled=true;}
        };
    }
    bool ToggleUsb(string exe){
        lock(usbGate){
            if(usbDisposed)return false;
            if(usb!=null){StopUsb();return false;}
            var listener=new TcpListener(IPAddress.Loopback,UsbPort);
            listener.ExclusiveAddressUse=true;listener.Start(8);
            try{CmdAdb(exe,"--no-rebind "+Mapping+" "+Mapping);}
            catch{listener.Stop();throw;}
            usb=listener;adbExe=exe;
            Task.Run(()=>{
                while(true){
                    TcpClient c;
                    try{c=listener.AcceptTcpClient();}catch{return;}
                    if(!clients.Wait(0)){c.Close();continue;}
                    Task.Run(()=>{
                        try{
                            c.SendTimeout=2500;
                            Say(c.GetStream(),"DCTOOL-USB/1 "+pin+" "+Environment.MachineName);
                            c.ReceiveTimeout=2500;
                            if(c.GetStream().ReadByte()==1)Serve(c);
                        }catch{}finally{c.Close();clients.Release();}
                    });
                }
            });
            return true;
        }
    }
    void StopUsb(){
        lock(usbGate){
            if(usb==null)return;
            usb.Stop();usb=null;
            try{
                if(CmdAdb(adbExe,"--list").Split('\n').Any(line=>line.Trim().EndsWith(" "+Mapping+" "+Mapping)))
                    CmdAdb(adbExe,"--remove "+Mapping);
            }catch{}
        }
    }
}
