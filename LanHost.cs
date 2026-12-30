using System;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Web.Script.Serialization;

// Shared desktop and tray lifetime. The listener never accepts paths or executable commands.
internal sealed partial class LanHost : ApplicationContext {
    const int Port=48427;
    const string Signal=@"Local\DiffcutLanShowV1";
    static readonly string Home=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"DiffcutTool","Lan1");
    static string FileAt(string name){return Path.Combine(Home,name);}
    static readonly Encoding Utf=new UTF8Encoding(false);
    static string Hex(byte[] bytes){return BitConverter.ToString(bytes).Replace("-","").ToLowerInvariant();}
    static string Hash(byte[] bytes){using(var h=SHA256.Create())return Hex(h.ComputeHash(bytes));}
    static void Save(string name,byte[] data){
        var dest=FileAt(name);var temp=dest+"."+Guid.NewGuid().ToString("N");
        try{File.WriteAllBytes(temp,data);if(File.Exists(dest))File.Replace(temp,dest,null);else File.Move(temp,dest);}
        finally{File.Delete(temp);}
    }
    static X509Certificate2 Identity(){
        const string name="identity.bin";
        if(!File.Exists(FileAt(name))){
            using(var key=RSA.Create(2048)){
                var req=new CertificateRequest("CN=DCTool LAN",key,HashAlgorithmName.SHA256,RSASignaturePadding.Pkcs1);
                using(var c=req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1),DateTimeOffset.UtcNow.AddYears(10)))
                    Save(name,ProtectedData.Protect(c.Export(X509ContentType.Pfx),null,DataProtectionScope.CurrentUser));
            }
        }
        return new X509Certificate2(ProtectedData.Unprotect(File.ReadAllBytes(FileAt(name)),null,DataProtectionScope.CurrentUser));
    }
    readonly X509Certificate2 cert=Identity();
    readonly string pin;
    readonly Dictionary<string,string> peers;
    readonly object gate=new object();
    readonly Form panel=new Form{Text="DCTool · 局域网设备与任务",ClientSize=new Size(460,298),StartPosition=FormStartPosition.CenterScreen,MaximizeBox=false,FormBorderStyle=FormBorderStyle.FixedDialog,Font=new Font("Microsoft YaHei UI",10)};
    readonly ListBox list=new ListBox{Bounds=new Rectangle(18,100,424,108)};
    readonly NotifyIcon tray=new NotifyIcon();
    readonly Label status=new Label{Bounds=new Rectangle(18,68,424,28)};
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=500};
    readonly LanProgress meter=new LanProgress();
    readonly SemaphoreSlim clients=new SemaphoreSlim(20);
    readonly TcpListener tcp=new TcpListener(IPAddress.Any,Port);
    readonly UdpClient udp=new UdpClient(AddressFamily.InterNetwork);
    volatile string state="等待手机选择此电脑";
    int pending,active;
    DateTime nextPair;
    static bool Private(IPAddress ip){
        var b=ip.GetAddressBytes();
        return b.Length==4 && (b[0]==10 || b[0]==192 && b[1]==168 || b[0]==172 && b[1]>=16 && b[1]<=31 || b[0]==127 || b[0]==169 && b[1]==254);
    }
    static bool Local(IPAddress ip){
        if(!Private(ip))return false;
        if(IPAddress.IsLoopback(ip))return true;
        var b=ip.GetAddressBytes();
        foreach(var nic in NetworkInterface.GetAllNetworkInterfaces().Where(n=>n.OperationalStatus==OperationalStatus.Up))
            foreach(var a in nic.GetIPProperties().UnicastAddresses.Where(a=>Private(a.Address))){
                var mask=a.IPv4Mask.GetAddressBytes();var own=a.Address.GetAddressBytes();
                if(Enumerable.Range(0,4).All(i=>(b[i]&mask[i])==(own[i]&mask[i])))return true;
            }
        return false;
    }
    LanHost(EventWaitHandle signal,bool show){
        pin=Hash(cert.RawData);
        peers=File.Exists(FileAt("peers.json"))?new JavaScriptSerializer().Deserialize<Dictionary<string,string>>(File.ReadAllText(FileAt("peers.json"))):new Dictionary<string,string>();
        udp.Client.ExclusiveAddressUse=true;udp.Client.Bind(new IPEndPoint(IPAddress.Any,Port));
        tcp.ExclusiveAddressUse=true;tcp.Start(8);
        File.Delete(FileAt("disabled"));
        panel.Icon=Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        panel.Controls.Add(new Label{Bounds=new Rectangle(18,12,424,55),Text=Environment.MachineName+"   ·   "+pin.Substring(0,8)+"\r\n关闭此页或游戏库后仍接收。自启见设置 → 局域网。"});
        panel.Controls.Add(status);panel.Controls.Add(list);
        var remove=new Button{Text="解除选中绑定",Bounds=new Rectangle(18,225,145,40)};
        remove.Click+=(s,e)=>{lock(gate){if(list.SelectedIndex>=0 && !sending && active==0){
            peers.Remove(peers.Keys.ElementAt(list.SelectedIndex));Persist();RefreshList();
        }}};
        var off=new Button{Text="返回后台",Bounds=new Rectangle(278,225,164,40)};
        off.Click+=(s,e)=>panel.Hide();
        InitUsb();panel.Controls.Add(remove);panel.Controls.Add(off);
        panel.FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;panel.Hide();}};
        var unused=panel.Handle;RefreshList();
        tray.Icon=panel.Icon;tray.Text="DCTool · 局域网接收";tray.Visible=true;
        tray.DoubleClick+=(s,e)=>desktop.ShowLibrary();
        tray.ContextMenu=new ContextMenu(new[]{new MenuItem("打开游戏库",(s,e)=>desktop.ShowLibrary()),new MenuItem("设备与任务",(s,e)=>ShowPanel()),new MenuItem("停用接收并关闭自启",(s,e)=>desktop.Stop(true)),new MenuItem("彻底退出 DCTool（本次）",(s,e)=>desktop.Stop(false))});
        timer.Tick+=(s,e)=>{if(signal.WaitOne(0))ShowPanel();status.Text=Summary();remove.Enabled=active==0 && !sending && list.SelectedIndex>=0;};
        timer.Start();if(show)ShowPanel();
        Task.Run((Action)Discover);Task.Run((Action)Accept);
    }
    void ShowPanel(){panel.Show();panel.WindowState=FormWindowState.Normal;panel.Activate();}
    protected override void Dispose(bool disposing){
        if(disposing){stopping=true;lock(usbGate){usbDisposed=true;StopUsb();}meter.Dispose();timer.Dispose();tray.Visible=false;tray.Dispose();tcp.Stop();udp.Close();panel.Dispose();cert.Dispose();}
        base.Dispose(disposing);
    }
    void Persist(){Save("peers.json",Utf.GetBytes(new JavaScriptSerializer().Serialize(peers)));}
    void RefreshList(){lock(gate){list.Items.Clear();foreach(var item in peers)list.Items.Add(item.Value);}}
    void Discover(){
        while(!stopping)try{
            IPEndPoint from=null;var query=udp.Receive(ref from);
            if(query.Length!=13 || Utf.GetString(query)!="DCTOOL-LAN/1?" || !Local(from.Address))continue;
            var reply=Utf.GetBytes("DCTOOL-LAN/1 "+pin+" "+Environment.MachineName);
            udp.Send(reply,reply.Length,from);
        }catch(ObjectDisposedException){return;}catch(SocketException){Thread.Sleep(100);}
    }
    void Accept(){
        while(true)try{
            var c=tcp.AcceptTcpClient();
            if(!clients.Wait(0)){c.Dispose();continue;}
            Task.Run(()=>{try{Serve(c);}catch(Exception){ }finally{c.Dispose();clients.Release();}});
        }catch(Exception){return;}
    }
    static string Line(Stream s){
        var b=new byte[1024];for(int i=0;i<b.Length;i++){int x=s.ReadByte();if(x<0)throw new EndOfStreamException();if(x==10)return Utf.GetString(b,0,i);b[i]=(byte)x;}
        throw new InvalidDataException();
    }
    static void Say(Stream s,string text){
        var data=Utf.GetBytes(text.Replace('\n',' ').Replace('\r',' ')+"\n");
        s.Write(data,0,data.Length);s.Flush();
    }
    bool Approve(string name){
        using(var f=new Form{Text="DCTool · 绑定请求",StartPosition=FormStartPosition.CenterScreen,TopMost=true,ClientSize=new Size(422,175),FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,Font=panel.Font})
        using(var timeout=new System.Windows.Forms.Timer{Interval=45000}){
            f.Controls.Add(new Label{Bounds=new Rectangle(18,18,390,88),UseMnemonic=false,Text=name+"\r\n请求绑定这台电脑。允许后可直接发送游戏到后台裁剪。\r\n只接受刚刚在手机上发起的请求。"});
            var yes=new Button{Text="允许绑定",Bounds=new Rectangle(271,116,130,40),DialogResult=DialogResult.Yes};
            var no=new Button{Text="拒绝",Bounds=new Rectangle(135,116,120,40),DialogResult=DialogResult.No};
            f.Controls.Add(no);f.Controls.Add(yes);f.CancelButton=no;f.AcceptButton=no;
            timeout.Tick+=(s,e)=>f.Close();timeout.Start();return f.ShowDialog()==DialogResult.Yes;
        }
    }
    void Pair(SslStream stream,string encoded,string ip){
        string name=System.Text.RegularExpressions.Regex.Replace(Utf.GetString(Convert.FromBase64String(encoded)),@"[^\p{L}\p{Nd} ._-]","").Trim();
        if(name.Length==0||name.Length>60)return;
        name+="  ·  "+ip;
        lock(gate)if(stopping || Interlocked.CompareExchange(ref pending,1,0)!=0){Say(stream,"ERR 另一台设备正在请求绑定");return;}
        try{
            if(DateTime.UtcNow<nextPair || peers.Count>=32){Say(stream,"ERR 请稍后重试或清理绑定");return;}
            nextPair=DateTime.UtcNow.AddSeconds(6);
            if(!(bool)panel.Invoke(new Func<bool>(()=>Approve(name)))){Say(stream,"ERR 电脑已拒绝或确认超时");return;}
            var key=new byte[32];using(var rng=RandomNumberGenerator.Create())rng.GetBytes(key);
            string token=Hex(key),id=Hash(Utf.GetBytes(token));
            Say(stream,"TOKEN "+token);
            if(Line(stream)!="ACK")return;
            lock(gate){
                peers.Add(id,name+"  ·  "+DateTime.Now.ToString("MM-dd HH:mm"));
                try{Persist();}catch{peers.Remove(id);throw;}
            }
            panel.BeginInvoke(new Action(RefreshList));Say(stream,"OK");
        }finally{Interlocked.Exchange(ref pending,0);}
    }
    sealed class Lane : IDisposable {
        internal readonly string ticket=Guid.NewGuid().ToString("N");
        internal readonly ManualResetEventSlim ready=new ManualResetEventSlim();
        internal readonly ManualResetEventSlim done=new ManualResetEventSlim();
        internal IPAddress address;
        internal string peer;
        internal bool frozen;
        internal ReliableBond reliable;
        internal readonly List<SslStream> extra=new List<SslStream>();
        internal SslStream stream;
        public void Dispose(){done.Set();}
    }
    Lane pendingLane;
    void Attach(SslStream s,string key,IPAddress ip){
        Lane lane;
        lock(gate){
            lane=pendingLane;
            if(lane==null || lane.peer!=null || lane.ticket!=key || !lane.address.Equals(ip) || lane.stream!=null)return;
            Say(s,"GO");lane.stream=s;lane.ready.Set();
        }
        lane.done.Wait();
    }
    void Serve(TcpClient c){
        var ip=((IPEndPoint)c.Client.RemoteEndPoint).Address;
        if(!Local(ip))return;
        c.NoDelay=true;c.SendBufferSize=1024*1024;
        c.ReceiveTimeout=c.SendTimeout=12000;
        using(var s=new SslStream(c.GetStream(),false)){
            #if BOND_QA
            Track(s,c);
#endif
            s.AuthenticateAsServer(cert,false,SslProtocols.Tls12,false);
            string command=Line(s);bool pipeline=command=="PIPE";
            if(pipeline){Say(s,"PIPE1");command=Line(s);}
            var args=command.Split(' ');
            if(args.Length==2 && args[0]=="PAIR"){Pair(s,args[1],ip.ToString());return;}
            if(args.Length==2 && args[0]=="LANE"){c.ReceiveTimeout=c.SendTimeout=90000;Attach(s,args[1],ip);return;}
            if(args.Length==3 && args[0]=="JOIN"){c.ReceiveTimeout=c.SendTimeout=90000;JoinStream(s,args[1],args[2]);return;}
            if(IsDeviceCommand(args[0])){c.ReceiveTimeout=c.SendTimeout=90000;ServeDevice(s,args,ip);return;}
            bool reliable=args[0]=="CUT4";
            bool bond=reliable||args[0]=="CUT3";
            bool dual=bond||args[0]=="CUT2";
            long length;
            if(args.Length!=3||(!dual&&args[0]!="CUT")||!long.TryParse(args[2],out length)||length<22||length>32L<<30)return;
            string id=Guid.NewGuid().ToString("N"),dir=FileAt(id);
            lock(gate){
                if(!peers.ContainsKey(Hash(Utf.GetBytes(args[1])))){Say(s,"AUTH 请解除旧绑定后重新配对");return;}
                if(!Admit(id,pipeline)){Say(s,"ERR 电脑正在处理其他任务");return;}
            }
            Lane lane=null;string phase="upload";int? exitCode=null;
            try{
                c.ReceiveTimeout=c.SendTimeout=90000;
                if(new DriveInfo(Path.GetPathRoot(dir)).AvailableFreeSpace<length*4+(256L<<20))throw new IOException("电脑可用空间不足");
                Directory.CreateDirectory(dir);CompressionProfiles.SnapshotLan(dir);state="正在接收游戏 · "+ip;
                if(dual){
                    lane=new Lane{address=ip,peer=bond?Hash(Utf.GetBytes(args[1])):null};lock(gate)pendingLane=lane;
                    if(bond){
                        Say(s,(reliable?"READY4 ":"READY3 ")+lane.ticket);
                        c.ReceiveTimeout=20000;
                        string run=Line(s);
                        lock(gate){
                            lane.frozen=true;
                            if(lane.extra.Count==0||run!="RUN "+(lane.extra.Count+1))throw new IOException("聚合线路未就绪");
                        }
                        c.ReceiveTimeout=90000;
                        if(reliable)lane.reliable=new ReliableBond(this,s,lane.extra);
                        state="聚合接收 · "+(lane.extra.Count+1)+" 通道";
                    }else{
                    Say(s,"READY2 "+lane.ticket);
                    if(!lane.ready.Wait(14000))throw new IOException("第二通道连接超时");
                    }
                    Say(s,"GO");
                }else Say(s,"READY");
                                using(var f=File.Create(Path.Combine(dir,"in.zip"))){
                    string hash=Transfer(s,f,length,lane,true);
                    if((reliable?lane.reliable.ReadControl():Line(s))!=hash)throw new IOException("上传校验失败");
#if BOND_QA
                    Console.WriteLine("upload SHA OK "+hash);
#endif
                }
                phase="cut";Advance(id,1,lane,s);state="正在后台裁剪 · "+ip;meter.Publish(2);
                using(var p=Process.Start(CutStart(id)))
                using(var group=new WorkerGroup(p)){
                    try{
                        int ticks=0;while(!p.WaitForExit(350)){meter.Job(dir);if(++ticks%8!=0)continue;if(!reliable&&c.Client.Poll(0,SelectMode.SelectRead)&&c.Available==0)throw new IOException("连接中断");Control(lane,s,"WORK");}
                        exitCode=p.ExitCode;if(p.ExitCode!=0)throw new IOException(File.Exists(Path.Combine(dir,"error"))?File.ReadAllText(Path.Combine(dir,"error")):"PC 裁剪失败，请检查运行库");
                    }catch{group.Stop();p.WaitForExit(5000);throw;}
                }
                phase="return";Advance(id,2,lane,s);state="正在回传 · "+ip;
                using(var f=File.OpenRead(Path.Combine(dir,"out.zip"))){
                    Control(lane,s,"RESULT "+f.Length);
                    if(pipeline){
                        for(int wait=0;;wait++){
                            string pull=reliable?lane.reliable.ReadControl():Line(s);
                            if(pull=="PULL")break;
                            if(pull!="HOLD" || wait>=4320)throw new IOException("回传等待已超时");
                        }
                    }
                    outbound.Wait();
                    try{string hash=Transfer(f,s,f.Length,lane,false);Control(lane,s,hash);
#if BOND_QA
                    Console.WriteLine("download SHA sent "+hash);
#endif
                    }finally{outbound.Release();}
                }
                state="已回传 · "+ip;
            }catch(Exception ex){
                try{File.AppendAllText(FileAt("failures.log"),DateTimeOffset.Now.ToString("o")+" "+id+" "+args[0]+" "+phase+" "+ex.GetType().Name+" code="+ex.HResult+" worker="+exitCode+Environment.NewLine,Utf);}catch{}
                state="任务未完成 · "+ex.Message;try{Control(lane,s,"ERR "+ex.Message.Substring(0,Math.Min(200,ex.Message.Length)));}catch{}}
            finally{if(lane!=null)lane.Dispose();try{if(Directory.Exists(dir))Directory.Delete(dir,true);}catch{state="清理未完成："+dir;}finally{Depart(id);}}
        }
    }
    // A worker per TLS socket keeps the other socket moving when one stalls.
    // The caller is the sole file and SHA-256 owner. Each worker may read ahead
    // at most two blocks, keeping memory bounded independent of game size.
    sealed class Block {
        internal readonly byte[] bytes=new byte[256<<10];
        internal int count;
    }
    sealed class PipeWorker : IDisposable {
        internal const int Size=256<<10;
        readonly System.Collections.Concurrent.BlockingCollection<Block> empty=new System.Collections.Concurrent.BlockingCollection<Block>(3);
        readonly System.Collections.Concurrent.BlockingCollection<Block> full=new System.Collections.Concurrent.BlockingCollection<Block>(3);
        readonly CancellationTokenSource stop;
        internal readonly Task task;
        internal PipeWorker(Stream stream,bool rx,long size,int lane,int lanes,CancellationTokenSource token){
            stop=token;
            for(int i=0;i<3;i++)empty.Add(new Block());
            task=Task.Run(()=>{
                try{
                    for(long off=(long)lane*Size;off<size;off+=lanes*Size){
                        if(rx){
                            Block b=empty.Take(stop.Token);
                            b.count=(int)Math.Min(Size,size-off);
                            for(int start=0;start<b.count;){
                                int n=stream.Read(b.bytes,start,b.count-start);
                                if(n<1)throw new EndOfStreamException();
                                start+=n;
                            }
                            full.Add(b,stop.Token);
                        }else{
                            Block b=full.Take(stop.Token);
                            stream.Write(b.bytes,0,b.count);empty.Add(b,stop.Token);
                        }
                    }
                    if(!rx)stream.Flush();
                }catch{stop.Cancel();throw;}
            });
        }
        internal Block Take(bool rx){return (rx?full:empty).Take(stop.Token);}
        internal void Put(Block b,bool rx){(rx?empty:full).Add(b,stop.Token);}
        public void Dispose(){empty.Dispose();full.Dispose();}
    }
    string Transfer(Stream from,Stream to,long size,Lane lane,bool receive,bool directSend=false){
        if(lane!=null && lane.reliable!=null)return lane.reliable.Transfer(receive?to:from,size,receive);
        if(lane!=null && lane.peer!=null)return BondTransfer(from,to,size,lane,receive);
        int step=receive?1:directSend?8:7;
        var clock=Stopwatch.StartNew();long last=0,at=0,n=0;
        meter.Publish(step,0,size);
        using(var hash=new SHA256Cng())
        using(var cancel=new CancellationTokenSource()){
            var streams=lane==null?new Stream[]{receive?from:to}:new Stream[]{receive?from:to,lane.stream};
            var workers=streams.Select((stream,i)=>new PipeWorker(stream,receive,size,i,streams.Length,cancel)).ToArray();
            try{
                for(int k=0;n<size;k++){
                    PipeWorker worker=workers[k%workers.Length];
                    Block b=worker.Take(receive);
                    if(receive)to.Write(b.bytes,0,b.count);
                    else{
                        b.count=(int)Math.Min(PipeWorker.Size,size-n);
                        for(int pos=0;pos<b.count;){
                            int got=from.Read(b.bytes,pos,b.count-pos);if(got<=0)throw new EndOfStreamException();pos+=got;
                        }
                    }
                    hash.TransformBlock(b.bytes,0,b.count,null,0);n+=b.count;worker.Put(b,receive);
                    long now=clock.ElapsedMilliseconds;
                    if(now-last>=500){
                        meter.Publish(step,n,size,(n-at)*1000/(now-last));last=now;at=n;
                    }
                }
                foreach(var w in workers)w.task.GetAwaiter().GetResult();
                hash.TransformFinalBlock(new byte[0],0,0);to.Flush();
                return Hex(hash.Hash);
            }catch{
                cancel.Cancel();
                foreach(var stream in streams)try{stream.Close();}catch{}
                foreach(var w in workers)try{w.task.Wait();}catch{}
                throw;
            }finally{foreach(var w in workers)w.Dispose();}
        }
    }
    internal static int Cut(string id){
        Guid test;if(!Guid.TryParseExact(id,"N",out test)||!File.Exists(Path.Combine(FileAt(id),"in.zip")))return 2;
        var start=new ProcessStartInfo(Library.Python,"-I -B -X utf8 rpg/lan_cut.py "+id){WorkingDirectory=Library.Base,UseShellExecute=false,CreateNoWindow=true};
        using(var worker=Process.Start(start)){worker.WaitForExit();return worker.ExitCode;}
    }
}
