using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Compile with the launcher sources, /main:IconTests and the mascot resource.
class IconTests {
    static void Check(bool condition,string label){if(!condition)throw new Exception(label);}
    static Button Find(Form f,string text){return f.Controls.OfType<Button>().Single(x=>x.Text==text);}
    static void Snapshot(Form f,string name){
        if(!Directory.Exists("shots"))return;
        using(var bmp=new Bitmap(f.Width,f.Height)){
            f.DrawToBitmap(bmp,new Rectangle(Point.Empty,f.Size));bmp.Save("shots/"+name+".png");
        }
    }
    static void Picture(string path, Color color,ImageFormat format){
        using(var b=new Bitmap(180,90))using(var g=Graphics.FromImage(b)){
            g.Clear(color);b.Save(path,format);
        }
    }
    static void Rename(Library f,string name,bool cancel=false){
        f.BeginInvoke(new Action(delegate {
            var d=Application.OpenForms.Cast<Form>().Single(x=>x.Name=="GameNameDialog");
            if(name==null)Find(d,"恢复默认").PerformClick();else d.Controls["GameName"].Text=name;
            if(name=="星海漫游")Snapshot(d,"rename");
            Find(d,cancel?"取消":"保存名称").PerformClick();
        }));
        Find(f,"修改名称").PerformClick();
    }
    static Game Current(Library f){return (Game)f.Controls.OfType<ListBox>().Single(x=>x.Visible).SelectedItem;}
    static async Task Run(){
        Check(!Directory.Exists("game") && !File.Exists("diffcut-paths.json"),"run in empty directory");
        File.WriteAllText("diffcut-paths.json","{\"game\":\"game\"}");
        var p=StoragePaths.Load();Check(p.updates && p.share && p.level==9 && p.workers==10 && p.webp==1 && p.webpMethod==6 && p.webpQuality==92 && p.unity==0 && !p.unityDiff && !p.audioEnabled && p.audioQuality==7 && p.threads==6 && p.quality==255 && p.doubleClick && p.theme=="system","legacy defaults");
        p.updates=false;p.theme="light";p.Save();
        string a=Path.GetFullPath("game/One/Example"),b=Path.GetFullPath("game/Two/Example");
        foreach(var dir in new[]{a,b}){
            Directory.CreateDirectory(Path.Combine(dir,"js"));File.WriteAllText(Path.Combine(dir,"js/rmmz_core.js"),"");
            File.WriteAllText(Path.Combine(dir,"Game.exe"),"fixture");Picture(Path.Combine(dir,"icon.png"),Color.Blue,ImageFormat.Png);
        }
        var one=Game.Read(Path.Combine(a,"Game.exe"));var two=Game.Read(Path.Combine(b,"Game.exe"));
        Picture("test.png",Color.Red,ImageFormat.Png);Picture("test.jpg",Color.Green,ImageFormat.Jpeg);Picture("test.bmp",Color.Green,ImageFormat.Bmp);
        using(var fs=File.Create("test.ico"))SystemIcons.Information.Save(fs);
        using(var f=new Library()){
            f.Show();await Task.Delay(180);
            Check(f.SelectedGameFolder==a && Find(f,"加载翻译").Visible,"first selection");
            foreach(var name in new[]{"test.ico","test.jpg","test.bmp","test.png"}){
                using(var bitmap=GameArt.Thumbnail(name)){
                    f.ChangeIcon(one,bitmap);
                    if(name.EndsWith(".png"))Check(bitmap.GetPixel(64,2).A==0,"aspect ratio");
                }
                File.Delete(name);
            }
            File.WriteAllText("bad.png","bad");bool rejected=false;
            try {using(GameArt.Thumbnail("bad.png")){} }catch(Exception){rejected=true;}
            Check(rejected,"bad image");
            await Task.Delay(250);
            using(var pic=GameArt.Read(one))Check(pic.GetPixel(32,32).R>240,"custom");
            using(var pic=GameArt.Read(two))Check(pic.GetPixel(32,32).B>240,"independent");
            Check(GameArt.CustomName(one)==GameArt.CustomName(new Game{exe=Path.Combine(a,Game.Marker)}),"entry changed");
            Check(File.ReadAllText(one.exe)=="fixture" && Directory.GetFiles(a).Length==2,"game unchanged");
            Rename(f,"星海漫游");f.RefreshLibrary();
            Check(Current(f).name=="星海漫游" && Current(f).exe==one.exe && Current(f).Route()=="Game.exe","display only");
            var search=f.Controls.OfType<TextBox>().Single(x=>!x.Multiline);
            var list=f.Controls.OfType<ListBox>().Single(x=>x.Visible);
            search.Text="星海";Check(list.Items.Count==1 && f.SelectedGameFolder==a,"search alias");
            search.Text="Example";Check(list.Items.Count==2 && ((Game)list.Items[1]).name=="Example","same folder name isolation");
            search.Clear();Rename(f,"不保存",true);Check(Current(f).name=="星海漫游","cancel");
            Check(Library.ExportDestination(Path.GetFullPath(".."),Current(f),"keep").EndsWith("Example-独立版"),"export uses directory");
            Check(Directory.GetFiles(a).Length==2 && File.ReadAllText(one.exe)=="fixture","rename did not modify game");
            await Task.Delay(100);Snapshot(f,"library");f.Close();
        }
        using(var f=new Library()){
            f.Show();await Task.Delay(200);
            Check(Current(f).name=="星海漫游","name after restart");
            Rename(f,"  新名称 & 中文  ");Check(Current(f).name=="新名称 & 中文","replace");
            Rename(f,null);f.RefreshLibrary();Check(Current(f).name=="Example","default");
            Rename(f,"别名");Rename(f,"   ");Check(Current(f).name=="Example" && Directory.GetFiles("game/.dt-names").Length==0,"clear alias");
            Console.WriteLine("Names, paths, search, restart, isolation, cancel, reset OK");
            using(var pic=GameArt.Read(one))Check(pic.GetPixel(32,32).R>240,"restart");
            foreach(var choice in new[]{"取消","保存图标"}){
                f.BeginInvoke(new Action(delegate {
                    var d=Application.OpenForms.Cast<Form>().Single(x=>x.Text.StartsWith("更换图标 ·"));
                    Snapshot(d,"icon");Find(d,"恢复默认").PerformClick();Find(d,choice).PerformClick();
                }));
                Find(f,"更换图标").PerformClick();await Task.Delay(100);
                using(var pic=GameArt.Read(one))Check((choice=="取消"?pic.GetPixel(32,32).R:pic.GetPixel(32,32).B)>240,"reset/cancel");
            }
            Check(!File.Exists(Path.Combine(Library.GameFolder,GameArt.CustomName(one))),"reset file");f.Close();
        }
        Console.WriteLine("Icon import, replace, aspect, isolation, restart, cancel, reset and legacy settings OK");
    }
    [STAThread] static void Main(){Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);Application.ThreadException+=(s,e)=>{Console.Error.WriteLine(e.Exception);Environment.Exit(2);};Application.Idle+=Start;Application.Run();}
    static async void Start(object s,EventArgs e){Application.Idle-=Start;try{await Run();}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}finally{Application.ExitThread();}}
}
