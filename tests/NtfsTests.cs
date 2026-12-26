using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

class NtfsTests {
    static void Check(bool ok,string message) { if(!ok)throw new Exception(message); }
    static Button Find(Form f,string name) {return f.Controls.OfType<Button>().Single(x=>x.Text==name);}
    static void Capture(Form f,string path) {
        if(!Directory.Exists("shots"))return;
        using(var bitmap=new Bitmap(f.Width,f.Height)) {
            f.DrawToBitmap(bitmap,new Rectangle(Point.Empty,f.Size));
            bitmap.Save("shots/"+path+".png");
        }
    }
    static async Task Run() {
        Check(!Directory.Exists("game") && !File.Exists("diffcut-paths.json"),"run in an empty directory");
        foreach(Library.CompressionSupport support in Enum.GetValues(typeof(Library.CompressionSupport))) {
            var plan=new Library.CompressionPlan(support,"auto",false);
            Check(plan.Ntfs==(support==Library.CompressionSupport.Unavailable),"auto policy "+support);
            Check(!new Library.CompressionPlan(support,"on",true).Ntfs,"explicit copy "+support);
        }
        var payload=new byte[2*1024*1024];
        for(int i=0;i<payload.Length;i++)payload[i]=(byte)(i%64);
        var random=new byte[256*1024];new Random(31).NextBytes(random);
        foreach(var mode in new[]{"auto","off","on"}) {
            new StoragePaths {ntfs=mode,updates=false,theme="dark",withBundles=false}.Save();
            using(var f=new Library()) {
                f.Show();await Task.Delay(100);
                var future=new Game {name="new",engine="FutureEngine",kind="原版"};
                Check(f.JobLabel(future).Contains("NTFS")==(mode!="off"),"unregistered engine");
                foreach(var kind in new[]{"Windows","UnityFS","raw","XP"}) {
                    if(kind=="XP" && mode=="off")continue;
                    var name=kind+"-"+mode;
                    var src=Path.GetFullPath("fixtures/"+name);
                    Directory.CreateDirectory(src+"/assets");
                    File.WriteAllBytes(src+"/assets/payload.bin",payload);
                    File.WriteAllBytes(src+"/Game.exe",random);
                    if(kind=="XP")File.WriteAllBytes(src+"/Game.rgssad",random);
                    if(kind=="UnityFS"){
                        Directory.CreateDirectory(src+"/Game_Data");
                        File.WriteAllBytes(src+"/Game_Data/data.unity3d",random);
                    }
                    bool expect=kind!="raw" && (mode=="on" || (mode=="auto" && kind!="UnityFS"));
                    f.Import(src);
                    if(kind!="raw")Check(f.JobLabel(Game.Read(src+"/Game.exe")).Contains("NTFS")==expect,"label "+name);
                    await f.ProcessQueue(kind=="raw",true);
                    var dest="game/"+name;
                    var path=dest+"/assets/payload.bin";
                    Check(File.Exists(path),"missing "+name);
                    Check((File.GetAttributes(src+"/assets/payload.bin")&FileAttributes.Compressed)==0,"source modified");
                    Check(((File.GetAttributes(path)&FileAttributes.Compressed)!=0)==expect,"compression "+name);
                    Check(payload.SequenceEqual(File.ReadAllBytes(path)) && random.SequenceEqual(File.ReadAllBytes(dest+"/Game.exe")),"bytes "+name);
                    var game=Game.Read(dest+"/Game.exe");
                    Console.WriteLine(name+" compressed="+expect+" ratio="+game.Ratio);
                    if(expect)Check(game.Ratio<40,"ratio "+name);
                    if(name=="Windows-auto") {
                        var a=Find(f,"修改名称");var b=Find(f,"更换图标");
                        Check(a.Left==b.Left && a.Width==b.Width && a.Height==b.Height && a.Top>b.Bottom,"banner actions");
                        Capture(f,"main");
                        using(var d=new SettingsDialog(StoragePaths.Load())){
                            d.Show(f);Find(d,"压缩参数").PerformClick();Find(d,"其他").PerformClick();
                            Capture(d,"settings");d.Close();
                        }
                    }
                }
                f.Close();
            }
        }
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        Application.Idle+=Start;Application.Run();
    }
    static async void Start(object sender,EventArgs args) {
        Application.Idle-=Start;
        try{await Run();}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
        finally{Application.ExitThread();}
    }
}
