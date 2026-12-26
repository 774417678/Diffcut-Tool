using System;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

// Compile beside the portable Unity worker in an empty test library.
class LibraryCompressionTests {
    static void Check(bool ok,string message) {if(!ok)throw new Exception(message);}
    static bool Compressed(string file) {return (File.GetAttributes(file)&FileAttributes.Compressed)!=0;}
    static async Task Run() {
        Check(!Directory.Exists("game") && !File.Exists("diffcut-paths.json"),"use an isolated directory");
        new StoragePaths {updates=false,ntfs="off",theme="dark"}.Save();
        string source=Path.GetFullPath("original/Player");
        Directory.CreateDirectory(source);
        var payload=Enumerable.Range(0,1024*1024).Select(x=>(byte)(x%16)).ToArray();
        File.WriteAllBytes(source+"/Game.exe",payload);
        File.WriteAllText(source+"/save.dat","saved");
        using(var f=new Library()) {
            f.Show();await Task.Delay(120);
            f.Import(source);
            await f.ProcessQueue(true,true);
            var l=f.Controls.OfType<ListBox>().Single(x=>x.Visible);
            var game=(Game)l.SelectedItem;
            var button=f.Controls.OfType<Button>().Single(x=>x.Text=="启用压缩");
            Check(button.Visible && button.Enabled && !Compressed(game.exe),"raw import");
            using(var bmp=new Bitmap(f.Width,f.Height)) {
                f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));
                bmp.Save("library.png");
            }
            await f.CompressLibraryGame(game,message=>false);
            Check(!Compressed(game.exe),"cancel changed game");
            await f.CompressLibraryGame(game,message=>message.Contains("NTFS") && message.Contains("已关闭"));
            Check(Compressed(game.exe) && !Compressed(source+"/Game.exe"),"fallback scope");
            Check(payload.SequenceEqual(File.ReadAllBytes(game.exe)) && File.ReadAllText(game.Root+"/save.dat")=="saved","contents");
            Check(StoragePaths.Load().ntfs=="off" && !button.Visible && l.Items.Count==1,"no duplicate or global override");
            var release=f.Controls.OfType<Button>().Single(x=>x.Text=="解除 NTFS");
            Check(release.Visible && release.Enabled,"release available");
            using(var locked=File.Open(game.Root+"/save.dat",FileMode.Open,FileAccess.Read,FileShare.None)) {
                try {await f.ReleaseNtfsFor(game);throw new Exception("expected locked file");}
                catch(IOException) {}
                Check(Compressed(game.exe) && release.Visible,"retryable after partial release");
            }
            await f.ReleaseNtfsFor(game);
            Check(!Compressed(game.exe) && !Compressed(game.Root+"/save.dat") && button.Visible && !release.Visible,"release fallback");
            Check(!File.Exists(game.Root+"/.diffcut-size.txt") && payload.SequenceEqual(File.ReadAllBytes(game.exe)),"release receipt and payload");
            await f.CompressLibraryGame(game,message=>true);
            string data=game.Root+"/Game_Data";
            Directory.CreateDirectory(data);
            File.Copy("manager.bin",data+"/globalgamemanagers");
            File.WriteAllBytes(data+"/sample.resS",payload);
            f.RefreshLibrary();
            Check(release.Visible && button.Visible,"newly supported game");
            // Use the original selection to verify a fresh engine probe at click time.
            await f.CompressLibraryGame(game,message=>message.Contains("Unity") && !message.Contains("未匹配"));
            var packed=l.Items.Cast<Game>().Single(x=>x.kind=="UnityFS");
            Check(packed.PackedBytes==CompressionRatio.TryMeasure(packed.Root,System.Threading.CancellationToken.None),"stale NTFS receipt");
            Check(File.ReadAllText(packed.Root+"/save.dat")=="saved" && File.Exists(data+"/sample.resS"),"save and original");
            l.ClearSelected();l.SelectedItem=packed;
            Check(!button.Visible && f.Controls.OfType<Button>().Single(x=>x.Text=="重打包").Visible,"packed actions");
            var bad=Path.GetFullPath("game/Invalid");
            Directory.CreateDirectory(bad+"/Game_Data");
            File.WriteAllBytes(bad+"/Game.exe",payload);
            f.RefreshLibrary();
            try {
                await f.CompressLibraryGame(Game.Read(bad+"/Game.exe"),message=>true);
                throw new Exception("invalid Unity input unexpectedly succeeded");
            } catch(IOException) {}
            Check(!Compressed(bad+"/Game.exe") && !Directory.GetDirectories("game",".dt-*").Any(),"no silent fallback on failure");
            Console.WriteLine("Library action, cancel, fallback, fresh detection, Unity packing, save and failure OK");
            f.Close();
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