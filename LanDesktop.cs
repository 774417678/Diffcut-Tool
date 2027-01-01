using System;
using System.IO;
using System.Threading;
using System.Windows.Forms;
using System.Diagnostics;
using Microsoft.Win32;

internal sealed partial class LanHost {
    const string RunKey=@"Software\Microsoft\Windows\CurrentVersion\Run", RunName="DCTool.LanReceiver";
    const string Wake=@"Local\DiffcutDesktopShowV2";
    static string StablePath { get {return FileAt(@"Receiver\Diffcut Tool.exe");} }
    static bool IsStable {get{return String.Equals(Application.ExecutablePath,StablePath,StringComparison.OrdinalIgnoreCase);}}
    internal static string Original {get{return IsStable?WorkerPath():Application.ExecutablePath;}}
    internal static string AppRoot {get{return Path.GetDirectoryName(Original)+Path.DirectorySeparatorChar;}}
    internal static bool AutoStart {get{using(var k=Registry.CurrentUser.OpenSubKey(RunKey))return k!=null && k.GetValue(RunName) is string;}}
    internal static void SetAuto(bool on){
        using(var k=Registry.CurrentUser.CreateSubKey(RunKey)){
            if(on){
                string command="\""+Original+"\" --lan-login";
                if(command.Length>260 || command.IndexOf('%')>=0)throw new IOException("请将便携包移到较短且不含 % 的路径再启用自启。");
                k.SetValue(RunName,command,RegistryValueKind.String);
            }else k.DeleteValue(RunName,false);
        }
    }
    static Desktop desktop;
    internal static int StartDesktop(bool login){
        if(login && (!AutoStart || File.Exists(FileAt("disabled"))))return 0;
        if(!IsStable){
            using(var m=new Mutex(false,@"Local\DiffcutReceiverInstallV1")){
                try{if(!m.WaitOne(12000))throw new IOException("等待接收端启动超时");}catch(AbandonedMutexException){}
                try{
                    EventWaitHandle old;
                    if(EventWaitHandle.TryOpenExisting(Wake,out old)){
                        using(old){
                            if(!login){
                                if(!File.Exists(FileAt("desktop.source")) || !String.Equals(File.ReadAllText(FileAt("desktop.source")),Application.ExecutablePath,StringComparison.OrdinalIgnoreCase) || Hash(File.ReadAllBytes(StablePath))!=Hash(File.ReadAllBytes(Application.ExecutablePath)))
                                    MessageBox.Show("另一个目录或版本的 DCTool 正在运行。请等任务结束，从托盘彻底退出后再打开新版。","DCTool");
                                else old.Set();
                            }
                        }return 0;
                    }
                    string exe=StableReceiver(Application.ExecutablePath,Home);
                    Save("desktop.source",Utf.GetBytes(Application.ExecutablePath));
                    if(!login && AutoStart)SetAuto(true);
                    var start=new ProcessStartInfo(exe,login?"--lan-login":"--desktop"){WorkingDirectory=AppRoot,UseShellExecute=false};
                    start.EnvironmentVariables[WorkerKey]=Application.ExecutablePath;
                    using(var p=Process.Start(start)){
                        for(int i=0;i<120;i++){
                            if(EventWaitHandle.TryOpenExisting(Wake,out old)){old.Dispose();return 0;}
                            if(p.WaitForExit(50))return p.ExitCode;
                        }
                    }return 0;
                }finally{m.ReleaseMutex();}
            }
        }
        bool first;
        using(var wake=new EventWaitHandle(false,EventResetMode.AutoReset,Wake,out first)){
            if(!first){if(!login)wake.Set();return 0;}
            Directory.SetCurrentDirectory(AppRoot);
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            using(desktop=new Desktop(wake)){
                desktop.Begin(login);if(desktop.main!=null || desktop.server!=null)Application.Run(desktop);
            }return 0;
        }
    }
    internal static void Open(bool show){if(desktop!=null)desktop.Listen(show);else if(show)Process.Start(Original);}
    internal static void ApplyLogin(bool on){
        SetAuto(on);
        if(on){File.Delete(FileAt("disabled"));Open(false);}
    }
    // Closing just the library leaves the tray alive. The installer waits for this PID.
    internal static void HandOffUpdate(Library owner,Action spawn){
        var d=desktop;
        if(d==null){spawn();return;}
        if(d.main!=owner)throw new IOException("更新窗口已变化，请重新打开启动器。");
        d.HandOffUpdate(spawn);
    }
    internal void StartWhenIdle(Action spawn){
        lock(gate){
            if(stopping || active!=0 || pending!=0 || sending)throw new IOException("请先结束局域网传输或绑定请求，再安装更新。");
            spawn();
            stopping=true;
        }
    }
    sealed class Desktop:ApplicationContext {
        internal Library main; internal LanHost server;
        EventWaitHandle signal,modern;
        readonly System.Windows.Forms.Timer poll=new System.Windows.Forms.Timer{Interval=300};
        internal Desktop(EventWaitHandle wake){poll.Tick+=(s,e)=>{if(wake.WaitOne(0))ShowLibrary();};poll.Start();}
        internal void Begin(bool login){if(!login){ShowLibrary();Listen(false);}else Listen(false);}
        internal void ShowLibrary(){
            if(main==null || main.IsDisposed){
                main=new Library();main.FormClosed+=(s,e)=>{main=null;if(server==null)ExitThread();else server.panel.Hide();};
                main.Show();
            }else {main.Show();main.WindowState=FormWindowState.Normal;main.Activate();}
        }
        internal void Listen(bool show){
            if(server!=null){if(show)server.ShowPanel();return;}
            if(!show && File.Exists(FileAt("disabled")))return;
            bool first;signal=new EventWaitHandle(false,EventResetMode.AutoReset,Signal,out first);
            if(!first){if(show)signal.Set();signal.Dispose();signal=null;
                if(main!=null)MessageBox.Show("旧版接收端仍在运行。请待任务结束后关闭旧版接收，再点本窗口的「局域网裁剪」。","DCTool · 接收端冲突");return;}
            try{
                modern=new EventWaitHandle(false,EventResetMode.ManualReset,@"Local\DiffcutLanFixedV1");
                server=new LanHost(signal,show);
            }catch(Exception ex){Release();try{Save("error.log",Utf.GetBytes(ex.ToString()));}catch{}if(main!=null)MessageBox.Show(ex.Message,"DCTool · 接收失败");}
        }
        void Release(){if(server!=null){server.Dispose();server=null;}if(modern!=null){modern.Dispose();modern=null;}if(signal!=null){signal.Dispose();signal=null;}}
        internal void HandOffUpdate(Action spawn){
            if(server==null)spawn();else server.StartWhenIdle(spawn);
            poll.Stop();Release(); // main.FormClosed now exits the application context.
        }
        internal void Stop(bool disable){
            if(main!=null && main.Modal){return;}
            if(main!=null && !main.Enabled){MessageBox.Show("请先关闭当前对话框。");return;}
            var host=server;
            lock(host.gate){if(host.active!=0||host.pending!=0||host.sending){MessageBox.Show("请先结束当前任务或绑定请求。");return;}host.stopping=true;}
            try{
                if(disable){SetAuto(false);Save("disabled",new byte[0]);}
                else if(main!=null){main.Close();if(main!=null){host.stopping=false;return;}}
                Release();if(main==null)ExitThread();
            }catch(Exception ex){host.stopping=false;MessageBox.Show(ex.Message,"DCTool");}
        }
        protected override void Dispose(bool disposing){if(disposing){poll.Dispose();Release();}base.Dispose(disposing);}
    }
    volatile bool stopping;
}
