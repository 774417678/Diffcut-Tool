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
            var saved=StoragePaths.Load();Check(saved.unity==3 && saved.level==9 && saved.theme=="dark","saved values");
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
        var after=StoragePaths.Load();Check(after.unity==3 && after.level==9,"queue must not change defaults");
        Console.WriteLine("Validated popup interactions: "+clicks);
    }
    static async Task TestSettings(SettingsDialog d) {
            await Task.Delay(60);
            foreach(var page in new[]{"RPG Maker","Unity","启动器"}) {
                Console.WriteLine("Clicking: "+page);Button(d,page).PerformClick();
                var p=Current(d);
                for(int n=0;n<(page=="启动器"?3:4);n++) {
                    await Choose(p,n);
                    if(page=="Unity")Check(d.Controls.OfType<NumericUpDown>().Where(c=>c.Visible).All(c=>c.Enabled==(n>=2)),"Crunch controls");
                }
                await Choose(p,-1);
            }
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
