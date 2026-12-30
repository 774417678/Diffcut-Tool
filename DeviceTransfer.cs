using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Security;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class Library {
    void SendGames(){
        Game[] selected=SelectedGames();if(busy||launching!=0||selected.Length==0)return;
        foreach(var g in selected)if(!InsideLibrary(g.Root)||Linked(g.exe))throw new IOException("请选择游戏库内非链接的游戏目录。");
        LanHost.ChooseDevice(this,selected);
    }
    internal static Task PackForDevice(string root,string dest,CancellationToken token){
        if(!InsideLibrary(root))throw new IOException("游戏目录已移动，请刷新游戏库。");
        return RunWorker("rpg/lan_send.py",new {root,dest},null,token,Path.GetDirectoryName(dest));
    }
}

internal sealed partial class LanHost {
    // Acquire only while writing the body. A CUT waiting for PULL owns no bandwidth.
    readonly SemaphoreSlim outbound=new SemaphoreSlim(1,1);
    readonly Dictionary<string,DateTime> seenDevices=new Dictionary<string,DateTime>();
    readonly Dictionary<string,string> deviceRoutes=new Dictionary<string,string>();
    readonly Dictionary<string,Offer> offers=new Dictionary<string,Offer>();
    volatile bool sending;
    sealed class Offer {
        internal readonly string id=Guid.NewGuid().ToString("N");
        internal string peer,path,name;internal long bytes;
        internal volatile string phase="等待手机确认";
        internal volatile bool verified,finished,imported;
        internal SslStream stream;
        internal void End(string text,bool ok=false){if(finished)return;phase=text;imported=ok;finished=true;}
    }
    static bool IsDeviceCommand(string cmd){return cmd=="INBOX"||cmd=="FETCH"||cmd=="IMPORTED"||cmd=="FAILED"||cmd=="DECLINE";}
    void ServeDevice(SslStream s,string[] args,IPAddress ip){
        string cmd=args[0];if(args.Length!=(cmd=="INBOX"?2:3)){Say(s,"ERR 请求格式错误");return;}
        string peer=Hash(Utf.GetBytes(args[1])),response=null;Offer job=null;
        lock(gate){
            if(stopping||!peers.ContainsKey(peer))response="AUTH 设备未绑定";
            else if(cmd=="INBOX"){
                seenDevices[peer]=DateTime.UtcNow;deviceRoutes[peer]=IPAddress.IsLoopback(ip)?"USB":ip.ToString();
                var item=offers.Values.FirstOrDefault(o=>o.peer==peer&&!o.finished&&!o.verified&&o.stream==null);
                response=item==null?"EMPTY":"OFFER "+item.id+" "+item.bytes+" "+Convert.ToBase64String(Utf.GetBytes(item.name));
            }else if(!offers.TryGetValue(args[2],out job)||job.peer!=peer||job.finished)response="ERR 任务已失效";
            else if(cmd=="FETCH"){
                if(job.stream!=null||job.verified)response="ERR 任务已领取";
                else {job.stream=s;job.phase="等待发送通道";}
            }else if(cmd=="IMPORTED"&&!job.verified)response="ERR 尚未校验";
            else {job.End(cmd=="IMPORTED"?"已入库":cmd=="DECLINE"?"手机已拒绝或取消":"手机接收或入库失败，请查看手机任务队列",cmd=="IMPORTED");response="OK";}
        }
        if(response!=null){Say(s,response);return;}
        bool held=false;
        try{
            while(!(held=outbound.Wait(2500))){if(job.finished)return;Say(s,"WAIT");}
            if(job.finished)return;
            using(var file=File.OpenRead(job.path)){
                if(file.Length!=job.bytes)throw new IOException("发送包已改变");
                job.phase="正在发送";Say(s,"GAME "+job.bytes);
                string sum=Transfer(file,s,job.bytes,null,false,true);Say(s,sum);
            }
            if(Line(s)!="VERIFIED")throw new IOException("手机校验失败");
            lock(gate){if(job.finished)return;job.phase="已校验，等待手机入库";job.verified=true;}
            Say(s,"OK");
        }catch(Exception ex){lock(gate)job.End("传输中断："+ex.Message);}
        finally{if(held){meter.ClearStage(2);outbound.Release();}lock(gate)job.stream=null;}
    }
    internal static void ChooseDevice(Library owner,Game[] games){
        Open(false);var host=desktop==null?null:desktop.server;
        if(host==null){MessageBox.Show(owner,"请先启用局域网收发，并在手机端绑定电脑。","发送到设备");return;}
        host.Picker(owner,games);
    }
    void Picker(Library owner,Game[] games){
        if(sending){MessageBox.Show(owner,"已有发送任务正在进行。");return;}
        using(var dialog=new Form{Text="发送到设备 · "+games.Length+" 个游戏",Font=panel.Font,ClientSize=new Size(530,353),StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false})
        using(var timer=new System.Windows.Forms.Timer{Interval=650})
        using(var cancel=new CancellationTokenSource()){
            var devices=new ComboBox{Bounds=new Rectangle(18,49,494,34),DropDownStyle=ComboBoxStyle.DropDownList};
            var hint=new Label{Bounds=new Rectangle(18,13,498,32),Text="请在已绑定的手机上打开游戏库，选择可写目录。"};
            var rows=new ListBox{Bounds=new Rectangle(18,95,494,146),HorizontalScrollbar=true,IntegralHeight=false};
            foreach(var g in games)rows.Items.Add(g.Title+"  ·  待发送");
            var info=new Label{Bounds=new Rectangle(18,250,494,36),Text="直接传输 MV / MZ 网页资源，不裁剪，不含存档，不覆盖同名游戏。"};
            var start=new Button{Bounds=new Rectangle(382,297,130,40),Text="发送到设备",Enabled=false};
            var close=new Button{Bounds=new Rectangle(254,297,115,40),Text="关闭"};
            var manage=new Button{Bounds=new Rectangle(18,297,132,40),Text="管理绑定"};
            dialog.Controls.AddRange(new Control[]{hint,devices,rows,info,start,close,manage});
            var keys=new List<string>();var batch=new List<Offer>();bool done=false;
            Action refresh=()=>{
                if(sending||done){for(int i=0;i<batch.Count;i++){string text=games[i].Title+"  ·  "+batch[i].phase;if((string)rows.Items[i]!=text)rows.Items[i]=text;}return;}
                string old=devices.SelectedIndex<0?null:keys[devices.SelectedIndex];
                lock(gate){var online=peers.Keys.Where(k=>seenDevices.ContainsKey(k)&&(DateTime.UtcNow-seenDevices[k]).TotalSeconds<16).ToList();
                    if(!keys.SequenceEqual(online)){keys=online;devices.Items.Clear();foreach(string k in keys)devices.Items.Add(peers[k].Split(new[]{"  ·  "},StringSplitOptions.None)[0]+"  ·  "+deviceRoutes[k]+"  ·  "+k.Substring(0,6));
                        if(keys.Count>0)devices.SelectedIndex=old==null&&keys.Count==1?0:keys.IndexOf(old);}}
                start.Enabled=devices.SelectedIndex>=0;
                hint.Text=keys.Count>0?"已连接设备  ·  发送后请在手机上确认接收":"正在等待设备… 请在新版手机端绑定电脑并打开已授权的游戏库。";
            };
            timer.Tick+=(s,e)=>refresh();timer.Start();refresh();
            manage.Click+=(s,e)=>{dialog.Close();ShowPanel();};
            close.Click+=(s,e)=>{if(sending){cancel.Cancel();close.Enabled=false;}else dialog.Close();};
            dialog.FormClosing+=(s,e)=>{if(sending){cancel.Cancel();e.Cancel=true;}};
            start.Click+=async(s,e)=>{
                if(sending||devices.SelectedIndex<0)return;
                string peer=keys[devices.SelectedIndex];
                lock(gate)if(!peers.ContainsKey(peer)||!seenDevices.ContainsKey(peer)||(DateTime.UtcNow-seenDevices[peer]).TotalSeconds>=16){refresh();return;}
                sending=true;devices.Enabled=start.Enabled=manage.Enabled=false;close.Text="取消剩余";
                hint.Text="请在手机上逐项确认，完成入库后这里会显示结果。";
                try{
                    for(int i=0;i<games.Length;i++){
                        var g=games[i];var o=new Offer{peer=peer,name=SafeName(g.Title)};batch.Add(o);
                        if(cancel.IsCancellationRequested){o.End("未发送");continue;}
                        var dir=FileAt("send-"+o.id);o.path=Path.Combine(dir,"game.zip");
                        try{
                            o.phase="正在打包";refresh();Directory.CreateDirectory(dir);
                            await Library.PackForDevice(g.Root,o.path,cancel.Token);cancel.Token.ThrowIfCancellationRequested();
                            o.bytes=new FileInfo(o.path).Length;o.phase="等待手机确认";
                            lock(gate)offers.Add(o.id,o);
                            var until=DateTime.UtcNow.AddMinutes(5);
                            while(!o.finished&&!o.verified){
                                cancel.Token.ThrowIfCancellationRequested();
                                lock(gate){if(o.stream!=null)until=DateTime.UtcNow.AddMinutes(5);else if(DateTime.UtcNow>until)o.End("等待手机确认超时");}
                                await Task.Delay(200);
                            }
                        }catch(Exception ex){lock(gate)o.End(cancel.IsCancellationRequested?"已取消":"发送失败："+ex.Message);}
                        {
                            SslStream link;lock(gate)link=o.stream;
                            if(link!=null&&!o.verified)await Task.Run(()=>{try{link.Close();}catch{}});
                            for(int k=0;k<100;k++){lock(gate){if(o.stream==null)break;}await Task.Delay(50);}
                            try{File.Delete(o.path);Directory.Delete(dir);}catch(IOException){}catch(UnauthorizedAccessException){}
                        }
                    }
                    var deadline=DateTime.UtcNow.AddMinutes(30);
                    while(batch.Any(o=>!o.finished)&&!cancel.IsCancellationRequested&&DateTime.UtcNow<deadline)await Task.Delay(300);
                }catch(Exception ex){hint.Text=ex.Message;}
                finally{
                    lock(gate)foreach(var o in batch){if(!o.finished)o.End(o.verified?"已传输，未收到入库确认":"已取消");offers.Remove(o.id);}
                    done=true;sending=false;refresh();close.Enabled=true;close.Text="关闭";
                    info.Text="已确认入库 "+batch.Count(o=>o.imported)+" / "+games.Length+" 个游戏，详情见上方列表。";
                    hint.Text="发送结束  ·  "+devices.Text;start.Visible=false;
                }
            };
            dialog.ShowDialog(owner);
        }
    }
    static string SafeName(string s){
        string name=new string(s.Select(c=>Char.IsControl(c)||Path.GetInvalidFileNameChars().Contains(c)?'_':c).ToArray()).Trim(' ','.');
        if(name.Length==0)name="Game";
        while(Utf.GetByteCount(name)>240)name=name.Substring(0,name.Length-1);
        return name.TrimEnd(' ','.');
    }
}
