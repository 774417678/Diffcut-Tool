using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Compile with the launcher sources into a temporary portable installation.
class ExportTests {
    static void Check(bool ok,string text) {if(!ok) throw new Exception(text);}
    static void Snapshot(Form f,string name) {
        if(!Directory.Exists("shots"))return;
        using(var bmp=new Bitmap(f.Width,f.Height)) {
            f.DrawToBitmap(bmp,new Rectangle(Point.Empty,f.Size));bmp.Save("shots/"+name+".png");
        }
    }
    static async Task Run() {
        Check(!File.Exists("diffcut-paths.json") && !Directory.Exists("game/Demo-Delta"),"isolated installation required");
        new StoragePaths {updates=false,theme="dark"}.Save();
        var root=Path.GetFullPath("game/Demo-Delta");Directory.CreateDirectory(root+"/js");
        File.WriteAllText(root+"/Game.exe","entry");File.WriteAllText(root+"/js/rmmz_core.js","// fixture");
        File.WriteAllText(root+"/index.html","<body></body>");
        File.WriteAllText(root+"/js/cgt-audio.json","{\"version\":1,\"codec\":\"vorbis\",\"quality\":5,\"count\":7,\"saved\":123}");
        var game=Game.Read(root+"/Game.exe");
        using(var f=new Library()) {
            f.Show();await Task.Delay(200);
            var export=f.Controls.OfType<Button>().Single(x=>x.Text=="导出游戏");
            Check(export.Visible && export.Enabled,"missing export");
            var dialogCheck=new TaskCompletionSource<bool>();
            f.BeginInvoke(new Action(delegate {
                var d=Application.OpenForms.OfType<ExportDialog>().Single();
                try {
                    Check(d.Mode=="keep" && !d.IncludeSaves,"unsafe defaults");
                    ((RadioButton)d.Controls["Full"]).Checked=true;
                    Check(d.Mode=="full","restore option");Snapshot(d,"export");
                    ((CheckBox)d.Controls["Saves"]).Checked=true;Check(d.IncludeSaves,"save opt-in");
                    dialogCheck.SetResult(true);
                } catch(Exception ex) {dialogCheck.SetException(ex);} finally {d.Close();}
            }));
            export.PerformClick();await dialogCheck.Task;
            var sample=Path.GetFullPath("fixture");Directory.CreateDirectory(sample+"/js");
            File.WriteAllText(sample+"/js/rmmz_core.js","");File.WriteAllText(sample+"/js/cgt-index.json","{}");
            File.WriteAllText(sample+"/.diffcut-loader","diffcut-rpg-v1");File.WriteAllText(sample+"/Game.exe","");
            var external=Game.Read(sample+"/Game.exe");
            Check(external.ExternalLoader && external.ProcessedRpg && !external.Shared,"external loader identification");
            using(var d=new ExportDialog(external,new Ink(true))) {
                d.Show();await Task.Delay(90);
                var thin=(RadioButton)d.Controls["DCTool"];Check(thin.Enabled,"DCTool option");
                thin.Checked=true;Check(d.Mode=="dctool","DCTool mode");Snapshot(d,"dctool");
                ((RadioButton)d.Controls["Keep"]).Checked=true;Check(d.Mode=="keep","standalone");
                ((RadioButton)d.Controls["Full"]).Checked=true;Check(d.Mode=="full","restore");d.Close();
            }
            string parent=Path.GetFullPath("../exports");Directory.CreateDirectory(parent);
            string keep=await f.ExportTo(game,parent,"keep",false);
            string full=await f.ExportTo(game,parent,"full",false);
            Check(File.Exists(keep+"/下载游戏后打不开点我.txt") && !File.Exists(full+"/下载游戏后打不开点我.txt"),"help marker");
            Check(File.Exists(full+"/有损压缩参数.json") && !File.Exists(full+"/js/cgt-audio.json"),"history");
            Check(File.Exists(root+"/js/cgt-audio.json"),"library mutated");
            Check(Library.ExportDestination(parent,game,"keep").EndsWith(" (2)"),"duplicate destination");
            Check(Library.DistributionWarning.Contains("必须使用导出游戏") && Library.DistributionWarning.Contains("请勿将有损压缩后的游戏进行分发"),"warning");
            f.Close();
        }
        Console.WriteLine("Export menu, defaults, both CLI roundtrips, history, duplicate names OK");
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        Application.Idle+=Start;Application.Run();
    }
    static async void Start(object sender,EventArgs e) {
        Application.Idle-=Start;
        try {await Run();} catch(Exception ex) {Console.Error.WriteLine(ex);Environment.ExitCode=1;}
        finally {Application.ExitThread();}
    }
}
