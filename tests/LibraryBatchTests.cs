using System;
using System.IO;
using System.Drawing;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

// Run beside a portable worker in an empty installation.
class LibraryBatchTests {
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,IntPtr l);
    [DllImport("user32.dll")] static extern bool GetKeyboardState(byte[] state);
    [DllImport("user32.dll")] static extern bool SetKeyboardState(byte[] state);
    static void Check(bool ok,string message) {if(!ok)throw new Exception(message);}
    static Button Button(Form f,string text) {return f.Controls.OfType<Button>().Single(b=>b.Text==text);}
    static void Click(GameList list,int index,int mod=0,bool right=false) {
        var before=new byte[256];GetKeyboardState(before);
        var state=new byte[256];
        if(mod!=0)state[mod]=128;
        var p=(IntPtr)(((list.GetItemRectangle(index).Top+14)<<16)|20);
        try {
            SetKeyboardState(state);
            SendMessage(list.Handle,right?0x204:0x201,(IntPtr)(right?2:mod==17?9:mod==16?5:1),p);
            SendMessage(list.Handle,right?0x205:0x202,IntPtr.Zero,p);
        } finally {SetKeyboardState(before);}
    }
    static async Task Run() {
        Check(!Directory.Exists("game") && !Directory.Exists("Shared") && !File.Exists("diffcut-paths.json"),"isolated directory required");
        new StoragePaths {runtime="custom-cache",updates=false,theme="dark"}.Save();
        try {new StoragePaths {runtime="game/sub"}.Validate();throw new Exception("nested runtime accepted");}catch(IOException){}
        foreach(var name in new[]{"ItemA","ItemB","ItemC","ItemD"}) {
            string root="game/"+name;
            Directory.CreateDirectory(root);
            File.WriteAllText(root+"/Game.exe",name);
        }
        using(var f=new Library()) {
            f.Show();await Task.Delay(100);
            Directory.CreateDirectory("Shared/www/js");
            Directory.CreateDirectory("Shared/www/save");
            File.WriteAllText("Shared/www/save/slot","save");
            File.WriteAllText("Shared/www/js/rpg_core.js","// fake");
            File.WriteAllText("Shared/www/index.html","<body></body>");
            File.WriteAllText("Shared/package.json","{\"main\":\"www/index.html\"}");
            foreach(var n in new[]{"Game.exe","nw.dll","nw_elf.dll","node.dll","ffmpeg.dll","icudtl.dat","resources.pak"})
                File.WriteAllText("Shared/"+n,n);
            Directory.CreateDirectory("Shared/www/img/pictures");
            using(var picture=new Bitmap(512,512)) {
                for(int y=0;y<512;y++)for(int x=0;x<512;x++)
                    picture.SetPixel(x,y,Color.FromArgb(x%256,y%256,(x*y)%256));
                picture.Save("Shared/www/img/pictures/gradient.png",System.Drawing.Imaging.ImageFormat.Png);
            }
            f.Import(Path.GetFullPath("Shared"));
            await f.ProcessQueue(false,true);
            var list=f.Controls.OfType<GameList>().Single();
            Check(File.Exists("game/Shared-Delta/.diffcut-nw") && Directory.Exists("custom-cache"),"shared import "+f.Controls.OfType<TextBox>().Single(t=>t.Multiline).Text);
            var menu=(ContextMenuStrip)typeof(Library).GetField("gameMenu",System.Reflection.BindingFlags.NonPublic|System.Reflection.BindingFlags.Instance).GetValue(f);
            Check(list.Items.Count==5 && list.SelectedIndices.Count==1,"initial selection");
            Click(list,0);Click(list,2,17);
            Check(list.SelectedIndices.Cast<int>().SequenceEqual(new[]{0,2}) && !Button(f,"启动游戏").Visible,"ctrl");
            Click(list,2,0,true);
            Check(menu.Visible && menu.Items[3].Text=="批量导出" && menu.Items[4].Text=="批量删除" && list.SelectedIndices.Count==2,"context preserves selection");
            menu.Close();Click(list,1,0,true);
            Check(menu.Visible && menu.Items[3].Text=="导出游戏" && menu.Items[4].Text=="删除游戏" && list.SelectedIndices.Count==1 && list.SelectedIndex==1,"single menu");
            menu.Close();
            Click(list,1);Click(list,3,16);
            Check(list.SelectedIndices.Cast<int>().SequenceEqual(new[]{1,2,3}),"shift");
            Button(f,"反选").PerformClick();
            Check(list.SelectedIndices.Cast<int>().SequenceEqual(new[]{0,4}),"invert");
            var selected=list.SelectedItems.Cast<Game>().ToArray();
            bool reviewed=false;
            f.BeginInvoke(new Action(()=>{
                var confirm=Application.OpenForms.Cast<Form>().Single(d=>d.Text=="批量删除");
                reviewed=confirm.Controls.OfType<ListBox>().Single().Items.Count==2 && confirm.AcceptButton==confirm.CancelButton;
                Button(confirm,"取消").PerformClick();
            }));
            Button(f,"批量删除").PerformClick();
            Check(reviewed && list.SelectedIndices.Count==2 && list.Items.Count==5,"delete confirmation");
            using(var bmp=new Bitmap(f.Width,f.Height)) {
                f.DrawToBitmap(bmp,new Rectangle(Point.Empty,bmp.Size));bmp.Save("batch.png");
            }
            var search=f.Controls.OfType<TextBox>().Single(c=>!c.Multiline);
            search.Text="Item";Click(list,0);Click(list,1,17);Button(f,"全选").PerformClick();
            Check(list.SelectedIndices.Count==4 && list.Items.Count==4,"filtered select all");
            search.Clear();
            Check(list.SelectedIndices.Count==4 && list.Items.Count==5,"retain selections");
            var shared=selected.Single(g=>g.Shared);
            Check(shared.LaunchInfo(shared.RuntimeKey(),2,false).FileName.StartsWith(Library.RuntimeFolder+"\\"),"runtime path");
            using(var dialog=new ExportDialog(selected,new Ink(true))) {
                Check(dialog.Mode=="keep" && !dialog.IncludeSaves,"mixed export defaults");
            }
            var output=Directory.CreateDirectory("../exports").FullName;
            Check(await f.ExportMany(selected,output,"keep",false)==2,"mixed export");
            Check(File.ReadAllText(output+"/ItemA-导出/Game.exe")=="ItemA","raw export");
            string mv=output+"/Shared-Delta-独立版";
            Check(File.Exists(mv+"/nw.dll") && File.Exists(mv+"/Game.exe") && !File.Exists(mv+"/www/save/slot"),"merged runtime");
            Check(await f.ExportMany(selected,output,"keep",true)==2 && File.ReadAllText(mv+" (2)/www/save/slot")=="save","non-overwrite with saves");
            Check(File.Exists(shared.exe) && !Directory.Exists("runtime"),"source preserved and default cache unused");
            f.DeleteSelection(selected,x=>false,paths=>{throw new Exception("cancel");});
            Check(selected.All(x=>Directory.Exists(x.Root)),"cancel");
            var trash=Directory.CreateDirectory("../trash").FullName;
            f.DeleteSelection(selected,x=>x.Length==2,paths=>{
                foreach(var root in paths)Directory.Move(root,Path.Combine(trash,Path.GetFileName(root)));
            });
            Check(list.Items.Count==3 && Directory.Exists("game/ItemB") && Directory.Exists(trash+"/Shared-Delta") && Directory.Exists(trash+"/ItemA"),"delete scope");
            try {
                f.DeleteSelection(selected,x=>true,paths=>{throw new Exception("stale path");});
                throw new Exception("stale validation");
            } catch(IOException){}
            f.Close();
            Console.WriteLine("Ctrl / Shift / menus / filter / mixed exports / custom NW / cancellation / removal scope OK");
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
