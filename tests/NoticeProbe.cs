using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Net;
using System.Net.Http;
using System.Windows.Forms;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
using System.Diagnostics;
class NoticeProbe {
 const BindingFlags F=BindingFlags.Instance|BindingFlags.NonPublic|BindingFlags.Public|BindingFlags.Static;
 static object Get(object o,string name){return o.GetType().GetField(name,F).GetValue(o);}
 static object Call(object o,string name,params object[] args){return o.GetType().GetMethod(name,F).Invoke(o,args);}
 static void Verify(bool ok,string tag){if(!ok)throw new Exception(tag);}
 class Mock:HttpMessageHandler {
  public string json;public int hits; public int ms=25;
  protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken t){
   Interlocked.Increment(ref hits);await Task.Delay(ms,t);if(json==null)throw new HttpRequestException("offline");
   return new HttpResponseMessage(HttpStatusCode.OK){Content=new StringContent(json)};
  }
 }
 static string News(string body){return "{\"title\":\"启动器公告\",\"body\":\""+body+"\"}";}
 static string Release(string tag){return tag==null?null:"{\"tag_name\":\"v"+tag+"\",\"draft\":false,\"prerelease\":false}";}
 static string history="diffcut-notices.txt",cache="diffcut-announcements.json";
 static string Read(){return File.Exists(history)?File.ReadAllText(history):"";}
 static void Pump(int ms){var sw=Stopwatch.StartNew();while(sw.ElapsedMilliseconds<ms){Application.DoEvents();Thread.Sleep(5);}}
 static string dark="dark",light="light";
 static void Config(string theme,bool on){File.WriteAllText("diffcut-paths.json","{\"theme\":\""+theme+"\",\"updates\":"+(on?"true":"false")+",\"agent\":false,\"game\":\"emptygame\",\"runtime\":\"emptyruntime\"}");}
 static void Case(string id,string tag,string contents,string want,bool version=false,string theme="dark",string mode=""){
  string before=Read();Config(theme,false);Mock r=new Mock{json=Release(tag)},n=new Mock{json=contents};
  using(var form=new Library())using(var timer=new System.Windows.Forms.Timer{Interval=45}){
   form.StartPosition=FormStartPosition.Manual;form.Location=new Point(-2800,-2100);form.Show();form.Activate();Pump(60);
   var cfg=(StoragePaths)Get(form,"storage");cfg.updates=mode!="disabled";bool any=want!=null||version;int dialogs=0;string text=null;bool action=false;Exception issue=null;
   timer.Tick+=(s,e)=>{var d=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Name=="StartupNotice");if(d==null)return;
    timer.Stop();try{dialogs++;var box=d.Controls["NewAnnouncements"] as TextBox;text=box==null?null:box.Text;action=d.Controls.ContainsKey("ViewUpdate");
     Verify(d.BackColor.ToArgb()==form.BackColor.ToArgb() && d.Owner==form,"theme + owner");Verify(Read()!=before,"shown not recorded");
     Verify(d.Controls.Cast<Control>().All(c=>d.ClientRectangle.Contains(c.Bounds)),"bounds");
     if(id=="combined"||id=="update"||id=="news"||id=="live")using(var bmp=new Bitmap(d.Width,d.Height)){d.DrawToBitmap(bmp,new Rectangle(Point.Empty,d.Size));bmp.Save(id+".png");}
    }catch(Exception ex){issue=ex;}finally{d.Close();timer.Start();}
   };timer.Start();
   if(mode=="defer"||mode=="toggle")form.Enabled=false;
   if(mode=="cancel"){r.ms=n.ms=350;}
   var task=(Task)Call(form,"CheckStartupAsync",r,n);
   if(mode=="cancel"){Pump(18);form.Close();}
   var watch=Stopwatch.StartNew();while(!task.IsCompleted && watch.ElapsedMilliseconds<3500)Pump(10);
   Verify(task.IsCompleted,"stuck "+id);task.GetAwaiter().GetResult();
   if(mode=="defer"||mode=="toggle"){
    Verify(dialogs==0 && Read()==before,"premature notice");if(mode=="toggle")cfg.updates=false;
    form.Enabled=true;form.Activate();Pump(30);Call(form,"OfferStartupNotice");
   }
   if(!form.IsDisposed)Call(form,"OfferStartupNotice");Pump(35);if(issue!=null)throw issue;
   Verify(dialogs==(any?1:0) && action==version && text==want,"case="+id+" dialogs="+dialogs+" got="+text+" action="+action+" active="+(Form.ActiveForm==form));
   if(!any)Verify(Read()==before,"unseen recorded");
   if(mode=="disabled")Verify(r.hits+n.hits==0,"disabled network");else if(mode!="cancel")Verify(r.hits==1 && n.hits==1,"request count");
   if(id=="duplicate")Verify(form.Controls.ContainsKey("NewRelease") && form.Controls["Announcements"].Text.Contains("2"),"manual access lost");
   if(!form.IsDisposed)form.Close();Console.WriteLine("PASS "+id+" windows="+dialogs+" requests="+r.hits+"/"+n.hits);
  }
 }
 static void Manual(){
  Config(dark,false);using(var root=new Library()){
   var dt=typeof(Library).Assembly.GetType("SettingsDialog");var req=new Mock{json=Release("3.8.1")};string before=Read();
   using(var settings=(Form)Activator.CreateInstance(dt,F,null,new object[]{StoragePaths.Load(),false,false,null},null)){
    settings.StartPosition=FormStartPosition.Manual;settings.Location=new Point(-3000,-2400);settings.Show();Pump(40);
    dt.GetProperty("UpdateHandler",F).SetValue(settings,req,null);Call(settings,"CheckNow");Pump(260);
    Verify(req.hits==1 && ((Button)Get(settings,"release")).Visible && Get(settings,"available").ToString()=="3.8.1" && before==Read(),"manual");settings.Close();
   }
  }Console.WriteLine("PASS manual check");
 }
 static void Live(){
  Config(dark,true);string before=Read();int dialogs=0;string actual=null;
  using(var main=new Library())using(var timer=new System.Windows.Forms.Timer{Interval=100}){
   timer.Tick+=(s,e)=>{var d=Application.OpenForms.Cast<Form>().FirstOrDefault(x=>x.Name=="StartupNotice");if(d!=null){dialogs++;var box=d.Controls["NewAnnouncements"] as TextBox;actual=box==null?"update":box.Text;using(var bmp=new Bitmap(d.Width,d.Height)){d.DrawToBitmap(bmp,new Rectangle(Point.Empty,d.Size));bmp.Save("live.png");}d.Close();}};timer.Start();
   main.StartPosition=FormStartPosition.Manual;main.Location=new Point(-2400,-1800);main.Show();main.Activate();var sw=Stopwatch.StartNew();
   while(sw.ElapsedMilliseconds<22000){Pump(50);var log=((Control)Get(main,"log")).Text;if(!(bool)Get(main,"fetching") && (log.Contains("启动检查")||main.Controls.ContainsKey("NewRelease")))break;}
   Pump(220);Console.WriteLine(Get(main,"newsState")+" | "+((Control)Get(main,"log")).Text.Split('\n').FirstOrDefault(x=>x.Contains("启动检查"))+" dialogs="+dialogs+" "+(actual??"").Split('\r')[0]);
   Verify(File.Exists(cache) && ((string)Get(main,"newsState")).Contains("已从"),"network");Verify(dialogs==(before==""?1:0) && Read()!="","live repeat");main.Close();
  }
 }
 [STAThread] static int Main(string[] args){try{
  Console.OutputEncoding=System.Text.Encoding.UTF8;Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
  int result=1; using(var loop=new ApplicationContext()){EventHandler start=null;start=(sender,ev)=>{Application.Idle-=start;try{result=Run(args);}catch(Exception error){Console.Error.WriteLine(error);}finally{loop.ExitThread();}};Application.Idle+=start;Application.Run(loop);}return result;}catch(Exception err){Console.Error.WriteLine(err);return 1;}} static int Run(string[] args){try{ Verify(File.Exists(".probe") && Path.GetFullPath(".").TrimEnd('\\')==Library.Base.TrimEnd('\\'),"isolated base");
  if(args.Length>0){Live();return 0;}
  string a=News("今天新增了启动提醒。\\n启动器会记住你看过的内容。"),b=News("旧公告"),c=News("修订版"),d=News("再次发布"),ver="3.2.0",head="【启动器公告】\r\n",initial="["+a+","+b+"]";
  string filters="{\"platform\":\"android\",\"title\":\"mobile\",\"body\":\"only\"},{\"minVersion\":\"4.0.0\",\"title\":\"future\",\"body\":\"later\"}";
  Case("disabled",ver,initial,null,false,dark,"disabled");Case("cancel",ver,initial,null,false,dark,"cancel");Case("offline",null,null,null);
  Case("toggle",ver,initial,null,false,dark,"toggle");Case("combined",ver,initial,head+"今天新增了启动提醒。\r\n启动器会记住你看过的内容。",true);
  Case("duplicate",ver,initial,null);Case("reorder",ver,"["+b+","+a+","+filters+"]",null);Case("edited",ver,"["+c+","+b+"]",head+"修订版");
  Case("update","3.2.1",null,null,true,light);Case("no-replay","3.2.0",null,null);Case("filtered","3.1.0","["+filters+"]",null);
  Case("news",null,"["+d+","+d+","+c+"]",head+"再次发布",false,light,"defer");Case("removed","2.8.1","[]",null);
  Case("corrupt","3.2.1","[broken",null);Case("two",null,"["+News("第一条")+","+News("第二条")+"]",head+"第一条\r\n\r\n"+head+"第二条");
  Manual();return 0;
 }catch(Exception ex){Console.Error.WriteLine(ex);return 1;}}
}
