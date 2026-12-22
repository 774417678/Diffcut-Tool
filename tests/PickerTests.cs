using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Threading.Tasks;

// Compile with the launcher sources and /main:PickerTests in an isolated writable directory.
class PickerTests {
    delegate bool EnumProc(IntPtr h,IntPtr l);
    [DllImport("user32.dll")] static extern bool EnumThreadWindows(uint thread,EnumProc proc,IntPtr l);
    [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr h,int m,IntPtr w,IntPtr l);
    static int clicks;
    static void Check(bool ok,string what) {if(!ok) throw new Exception(what);}
    static ContextMenuStrip Popup() {
        ContextMenuStrip result=null;
        EnumThreadWindows(GetCurrentThreadId(),delegate(IntPtr h,IntPtr l){
            var candidate=Control.FromHandle(h) as ContextMenuStrip;
            if(candidate!=null && candidate.Visible)result=candidate;
            return true;
        },IntPtr.Zero);
        return result;
    }
    static void Click(Control c,Point point) {
        IntPtr pos=(IntPtr)((point.Y<<16)|point.X),h=c.Handle;
        SendMessage(h,0x200,IntPtr.Zero,pos);
        SendMessage(h,0x201,(IntPtr)1,pos);
        SendMessage(h,0x202,IntPtr.Zero,pos);
    }
    static async Task Choose(Pick p,int index) {
        Check(p.Visible && p.Enabled,"picker unavailable");
        int before=p.SelectedIndex;
        p.PerformClick();
        var popup=Popup();Check(popup!=null,"missing menu for "+p.Text);
        // Dispatch within this message turn: another desktop app can legitimately
        // dismiss a live ToolStrip on focus change while the test is awaiting.
        popup.Update();
        Check(((ToolStripMenuItem)popup.Items[before]).Checked,"wrong checked item on reopen");
        if(index<0) popup.Close(ToolStripDropDownCloseReason.Keyboard);
        else {
            var r=popup.Items[index].Bounds;
            var point=new Point(r.Left+r.Width/2,r.Top+r.Height/2);
            Check(popup.GetItemAt(point)==popup.Items[index],"unreachable menu item");
            Click(popup,point);
        }
        await Task.Delay(45);
        Check(Popup()==null,"menu did not close");
        Check(p.SelectedIndex==(index<0?before:index),"wrong selection: "+p.Text);
        clicks++;
    }
    static Button Button(Form f,string text){return f.Controls.OfType<Button>().Single(b=>b.Text==text);}
    static Pick Current(Form f){return f.Controls.OfType<Pick>().Single(p=>p.Visible);}
    static async Task Run() {
        Check(!File.Exists(Path.Combine(Library.Base,"diffcut-paths.json")),"requires a clean test directory");
        var defaults = new StoragePaths();
        Check(defaults.level==9 && defaults.workers==10 && defaults.share && defaults.webp==1 && defaults.webpMethod==6 && defaults.webpQuality==92 && !defaults.audioEnabled && defaults.audioQuality==7 && defaults.unity==1 && defaults.withBundles && defaults.quality==255 && defaults.threads==6,"default compression profile");
        new StoragePaths {updates=false,withBundles=false}.Save();
        Check(!StoragePaths.Load().withBundles,"explicitly disabled Bundle remains disabled");
        new StoragePaths {updates=false}.Save();
        using(var f=new Library()) {
            f.Show();await Task.Delay(160);
            var check=new TaskCompletionSource<bool>();
            f.BeginInvoke(new Action(async delegate {
                var d=Application.OpenForms.OfType<SettingsDialog>().Single();
                try {
                    await TestSettings(d);check.SetResult(true);
                } catch(Exception err){ check.SetException(err);d.Close(); }
            }));
            Button(f,"设置").PerformClick();await check.Task;
            var saved=StoragePaths.Load();Check(saved.withBundles && saved.unity==3 && saved.level==9 && saved.theme=="dark" && saved.webp==2 && saved.webpMethod==0 && saved.webpQuality==97 && !saved.audioEnabled && saved.audioQuality==2,"saved values");
            foreach(var name in new[]{"Unity","MV"}) {
                Console.WriteLine("Queue: "+name);
                var root=Path.Combine(Library.Base,"fixtures",name);
                Directory.CreateDirectory(Path.Combine(root,name=="Unity"?"Game_Data":"www/js"));
                if(name=="MV")File.WriteAllText(Path.Combine(root,"www/js/rpg_core.js"),"");
                File.WriteAllText(Path.Combine(root,"Game.exe"),"");
                f.Import(root);await Task.Delay(120);
                var p=Current(f);Check(p.SelectedIndex==3,"initial queue value");
                for(int n=3;n>=0;n--)await Choose(p,n);
            }
            f.Close();
        }
        var after=StoragePaths.Load();Check(after.withBundles && after.unity==3 && after.level==9,"queue must not change defaults");
        string newLibrary=Path.Combine(Library.Base,"fixtures","自定义库");
        Directory.CreateDirectory(Path.Combine(newLibrary,"Test Game"));
        File.WriteAllText(Path.Combine(newLibrary,"Test Game","Game.exe"),"");
        using(var f=new Library()) {
            f.Show();await Task.Delay(160);
            await ChangeLibrary(f,newLibrary,false);
            Check(StoragePaths.Load().Games==newLibrary && Library.GameFolder==newLibrary,"custom library saved and activated");
            Check(f.Controls.OfType<ListBox>().Any(b=>b.Items.OfType<Game>().Any(g=>g.Root==Path.Combine(newLibrary,"Test Game"))),"custom library refreshed");
            await ChangeLibrary(f,newLibrary,true);
            Check(StoragePaths.Load().game==StoragePaths.DefaultGame && Library.GameFolder==new StoragePaths().Games,"portable default restored");
            Check(File.Exists(Path.Combine(newLibrary,"Test Game","Game.exe")),"switch must not move games");
            f.Close();
        }
        Console.WriteLine("Validated popup interactions: "+clicks+"; library path switch and reset");
    }
    static async Task ChangeLibrary(Library f,string custom,bool reset) {
        var check=new TaskCompletionSource<bool>();
        f.BeginInvoke(new Action(delegate {
            var d=Application.OpenForms.OfType<SettingsDialog>().Single();
            try {
                var original=(TextBox)d.Controls["DefaultGameLibrary"];
                var current=(TextBox)d.Controls["GameLibraryPath"];
                Check(original.Visible && original.ReadOnly && original.Text==new StoragePaths().Games,"default path display");
                Check(current.Visible && !current.ReadOnly && current.Text==Library.GameFolder,"active path display");
                if(reset){Button(d,"恢复默认路径").PerformClick();Check(current.Text==original.Text,"path-only reset");}
                else current.Text=custom;
                Button(d,"保存设置").PerformClick();
                check.SetResult(true);
            } catch(Exception ex) {check.SetException(ex);d.Close();}
        }));
        Button(f,"设置").PerformClick();await check.Task;
    }
    static async Task TestSettings(SettingsDialog d) {
            await Task.Delay(60);
            foreach(var page in new[]{"RPG Maker","Unity","启动器"}) {
                Console.WriteLine("Clicking: "+page);Button(d,page).PerformClick();
                var p=d.Controls.OfType<Pick>().Single(x=>x.Visible && x.Name!="WebP");
                var bundles=(CheckBox)d.Controls["WithBundles"];
                Check(bundles.Visible==(page=="Unity"),"Bundle checkbox page");
                if(page=="Unity") {
                    Check(bundles.Checked,"Bundle enabled by default");
                    bundles.Checked=false;Button(d,"重置此页").PerformClick();
                    Check(bundles.Checked,"Bundle reset");bundles.Checked=true;
                }
                if(page=="RPG Maker") {
                    var w=(Pick)d.Controls["WebP"];
                    var m=(NumericUpDown)d.Controls["WebPMethod"];var q=(NumericUpDown)d.Controls["WebPQuality"];
                    Check(w.SelectedIndex==1 && m.Enabled && q.Enabled && m.Value==6 && q.Value==92,"WebP defaults");
                    for(int i=0;i<=2;i++){await Choose(w,i);Check(m.Enabled==(i>0) && q.Enabled==(i>0),"WebP toggle");}
                    m.Value=0;q.Value=97;Button(d,"重置此页").PerformClick();
                    Check(w.SelectedIndex==1 && m.Enabled && m.Value==6 && q.Value==92,"WebP reset");
                    await Choose(w,2);m.Value=0;q.Value=97;
                }
                for(int n=0;n<(page=="启动器"?3:4);n++) {
                    await Choose(p,n);
                    if(page=="Unity")Check(d.Controls.OfType<NumericUpDown>().Where(c=>c.Visible).All(c=>c.Enabled==(n>=2)),"Crunch controls");
                }
                await Choose(p,-1);
            }
            Button(d,"RPG 音频").PerformClick();
            var enabled=(CheckBox)d.Controls["AudioEnabled"];var audio=Current(d);
            Check(!enabled.Checked && !audio.Enabled && audio.SelectedIndex==6 && audio.Text.StartsWith("Q7"),"audio default off, Q7");
            enabled.Checked=true;
            for(int i=0;i<9;i++) {await Choose(audio,i);Check(audio.Text.StartsWith("Q"+(i+1)),"audio quality");}
            enabled.Checked=false;Check(!audio.Enabled,"audio disabled");
            Button(d,"重置此页").PerformClick();Check(!enabled.Checked && !audio.Enabled && audio.SelectedIndex==6,"audio reset");
            enabled.Checked=true;await Choose(audio,1);enabled.Checked=false;
            Button(d,"保存设置").PerformClick();
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException+=(s,e)=>{Console.Error.WriteLine(e.Exception);Environment.Exit(2);};
        Application.Idle+=Start;Application.Run();
    }
    static async void Start(object s,EventArgs e) {
        Application.Idle-=Start;
        try{await Run();}catch(Exception ex){Console.Error.WriteLine(ex);Environment.ExitCode=1;}
        finally{Application.ExitThread();}
    }
}
