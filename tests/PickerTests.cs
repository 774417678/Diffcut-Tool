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
        int slow=0,delta=0;
        Presets.WarnUnity=(owner,text)=>{
            if(text.Contains("LZMA"))slow++;
            if(text.Contains("差分"))delta++;
        };
        var defaults = new StoragePaths();
        Check(defaults.theme=="dark" && defaults.level==9 && defaults.workers==12 && defaults.share && defaults.webp==1 && defaults.webpMethod==6 && defaults.webpQuality==92 && !defaults.audioEnabled && defaults.audioQuality==7 && defaults.unity==0 && !defaults.unityDiff && defaults.withBundles && defaults.quality==255 && defaults.threads==14,"default compression profile");
        var settings=Path.Combine(Library.Base,"diffcut-paths.json");
        File.WriteAllText(settings,"{\"game\":\"game\"}");
        Check(StoragePaths.Load().runtime=="runtime" && StoragePaths.Load().ntfs=="auto" && !StoragePaths.Load().rgssDelta && StoragePaths.Load().deltaWorkers==2 && !StoragePaths.Load().deltaDirect,"legacy performance settings default to two workers and no RGBA direct");
        var legacy = StoragePaths.Load();
        Check(legacy.theme=="dark" && legacy.workers==12 && legacy.threads==14,"missing keys inherit new defaults");
        File.WriteAllText(settings,"{\"theme\":\"system\",\"workers\":10,\"threads\":6}");
        var custom = StoragePaths.Load();
        Check(custom.theme=="system" && custom.workers==10 && custom.threads==6,"explicit existing settings stay unchanged");
        File.WriteAllText(settings,"{\"theme\":\"invalid\",\"workers\":0,\"threads\":17}");
        var invalid = StoragePaths.Load();
        Check(invalid.theme=="dark" && invalid.workers==12 && invalid.threads==14,"invalid values use new defaults");
        foreach(var count in new[]{-1,0,1,2,3,4,5}) {
            File.WriteAllText(settings,"{\"deltaWorkers\":"+count+"}");
            var current=StoragePaths.Load();
            Check(current.deltaWorkers==(count<0||count>4?2:count),"worker count normalization");
            current.Save();
            Check(StoragePaths.Load().deltaWorkers==current.deltaWorkers,"worker count round trip");
        }
        new StoragePaths {updates=false,withBundles=false}.Save();
        Check(!StoragePaths.Load().withBundles,"explicitly disabled Bundle remains disabled");
        using(var dialog=new SettingsDialog(new StoragePaths {unity=1,unityDiff=true,threads=12},repack:true)) {
            dialog.Show();await Task.Delay(80);
            var codec=Current(dialog);
            var diff=(CheckBox)dialog.Controls["UnityDiff"];
            var bundles=(CheckBox)dialog.Controls["WithBundles"];
            Check(!Button(dialog,"启动器").Visible && codec.SelectedIndex==1 && diff.Checked && !bundles.Enabled,"repack initial profile");
            Button(dialog,"重置此页").PerformClick();
            Check(codec.SelectedIndex==0 && !diff.Checked && bundles.Enabled,"repack reset");
            codec.SelectedIndex=2;bundles.Checked=false;
            foreach(var number in dialog.Controls.OfType<NumericUpDown>().Where(n=>n.Visible))
                number.Value=number.Maximum==16?4:190;
            Button(dialog,"开始重打包").PerformClick();
            var result=dialog.Result;
            Check(result.unity==2 && result.quality==190 && result.threads==4 && !result.withBundles && !result.unityDiff,"repack result");
            Check(StoragePaths.Load().unity==0 && StoragePaths.Load().threads==14 && !StoragePaths.Load().withBundles,"repack leaves defaults intact");
        }
        TestWorkerLaunchInfo();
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
            Check(slow==2 && delta==1,"settings warn only for user LZMA and delta transitions");
            var saved=StoragePaths.Load();Check(saved.ntfs=="off" && !saved.rgssDelta && saved.withBundles && saved.unity==3 && saved.level==9 && saved.theme=="dark" && saved.webp==2 && saved.webpMethod==0 && saved.webpQuality==97 && !saved.audioEnabled && saved.audioQuality==2 && saved.deltaWorkers==0 && saved.deltaDirect,"saved values");
            var toggle=(Button)f.Controls["ToggleTheme"];
            toggle.PerformClick();
            Check(StoragePaths.Load().theme=="light" && toggle.Text=="白天","one click switches to light");
            toggle.PerformClick();
            Check(StoragePaths.Load().theme=="dark" && toggle.Text=="黑夜","toggle back to dark");
            foreach(var name in new[]{"Unity","MV"}) {
                Console.WriteLine("Queue: "+name);
                var root=Path.Combine(Library.Base,"fixtures",name);
                Directory.CreateDirectory(Path.Combine(root,name=="Unity"?"Game_Data":"www/js"));
                if(name=="MV")File.WriteAllText(Path.Combine(root,"www/js/rpg_core.js"),"");
                File.WriteAllText(Path.Combine(root,"Game.exe"),"");
                f.Import(root);await Task.Delay(120);
                var p=Current(f);Check(p.SelectedIndex==3,"initial queue value");
                var diff=(CheckBox)f.Controls["UnityDiff"];
                Check(diff.Visible==(name=="Unity"),"diff visibility");
                if(diff.Visible) {
                    var unityJob=Game.Read(Path.Combine(root,"Game.exe"));
                    Check(f.JobLabel(unityJob)=="Unity · LZMA + Crunch + Bundle","queue shows LZMA and Crunch");
                    var dry=Button(f,"预估体积");
                    diff.AccessibilityObject.DoDefaultAction();
                    Check(diff.Checked && delta==2 && slow==2,"one warning when enabling delta");
                    Check(f.JobLabel(unityJob)=="Unity · LZMA · 图片差分","queue displays delta target");
                    Check(p.SelectedIndex==1 && !dry.Visible,"diff selects lossless LZMA and hides preview");
                    p.PerformClick();
                    var popup=Popup();
                    Check(popup!=null && !popup.Items[2].Enabled && !popup.Items[3].Enabled,"Crunch unavailable");
                    popup.Close();
                    toggle.PerformClick();
                    Check(!StoragePaths.Load().unityDiff && StoragePaths.Load().unity==3,"theme save does not persist temporary options");
                    diff.Checked=false;
                    Check(dry.Visible,"preview restored");
                }
                for(int n=3;n>=0;n--)await Choose(p,n);
                if(diff.Visible)Check(f.JobLabel(Game.Read(Path.Combine(root,"Game.exe")))=="Unity · LZ4HC + Bundle","codec change updates queue");
            }
            f.Close();
        }
        Check(slow==3 && delta==2,"queue warnings only from user changes");
        var after=StoragePaths.Load();Check(after.withBundles && after.unity==3 && after.level==9,"queue must not change defaults");
        string newLibrary=Path.Combine(Library.Base,"fixtures","自定义库");
        Directory.CreateDirectory(Path.Combine(newLibrary,"Test Game"));
        File.WriteAllText(Path.Combine(newLibrary,"Test Game","Game.exe"),"");
        using(var f=new Library()) {
            f.Show();await Task.Delay(160);
            await ChangeLibrary(f,newLibrary,false);
            Check(StoragePaths.Load().runtime=="custom-runtime" && Library.RuntimeFolder==Path.Combine(Library.Base,"custom-runtime"),"runtime persisted");
            Check(StoragePaths.Load().Games==Path.GetFullPath(newLibrary) && Library.GameFolder==Path.GetFullPath(newLibrary),"custom library saved and activated");
            Check(f.Controls.OfType<ListBox>().Any(b=>b.Items.OfType<Game>().Any(g=>g.Root==Path.GetFullPath(Path.Combine(newLibrary,"Test Game")))),"custom library refreshed");
            await ChangeLibrary(f,newLibrary,true);
            Check(StoragePaths.Load().runtime=="runtime" && StoragePaths.Load().game==StoragePaths.DefaultGame && Library.GameFolder==new StoragePaths().Games,"portable default restored");
            Check(File.Exists(Path.Combine(newLibrary,"Test Game","Game.exe")),"switch must not move games");
            f.Close();
        }
        Console.WriteLine("Validated popup interactions: "+clicks+"; library path switch and reset");
    }
    static void TestWorkerLaunchInfo() {
        const string env="DCTOOL_DELTA_WORKERS", direct="DCTOOL_DELTA_DIRECT", key="nwjs-v0.82.0-win-x64";
        var previous=Environment.GetEnvironmentVariable(env);
        var previousDirect=Environment.GetEnvironmentVariable(direct);
        try {
            Environment.SetEnvironmentVariable(env,null);
            Environment.SetEnvironmentVariable(direct,"1");
            foreach(var engine in new[]{"MV","MZ"}) {
                var root=Path.Combine(Library.Base,"fixtures","launch-"+engine);
                var js=Path.Combine(root,engine=="MV"?"www/js":"js");Directory.CreateDirectory(js);
                File.WriteAllText(Path.Combine(js,engine=="MV"?"rpg_core.js":"rmmz_core.js"),"");
                var exe=Path.Combine(root,"Game.exe");File.WriteAllText(exe,"");
                var original=Game.Read(exe).LaunchInfo(null,0,true);
                Check(!original.EnvironmentVariables.ContainsKey(env) && !original.EnvironmentVariables.ContainsKey(direct),"original strips inherited RGBA direct and does not receive worker count");
                File.WriteAllText(Path.Combine(js,"cgt-index.json"),"{}");
                File.WriteAllText(Path.Combine(js,"cgt-delta.js"),"");
                var embedded=Game.Read(exe);
                Check(embedded.LaunchInfo(null,0,true).EnvironmentVariables[env]=="0","embedded loader receives explicit zero");
                Check(embedded.LaunchInfo(null,0,true).EnvironmentVariables[direct]==(engine=="MV"?"1":null),"embedded loader enables RGBA direct only for MV");
                Check(!embedded.LaunchInfo(null,2).EnvironmentVariables.ContainsKey(direct),"off overrides inherited RGBA direct");
                File.WriteAllText(Path.Combine(root,"package.json"),"{}");
                var marker=Path.Combine(root,Game.Marker);File.WriteAllText(marker,key);
                var shared=Game.Read(marker).LaunchInfo(key,4,true);
                Check(shared.EnvironmentVariables[direct]==(engine=="MV"?"1":null),"shared NW.js enables RGBA direct only for MV");
                Check(shared.EnvironmentVariables[env]=="4" && Path.GetFullPath(shared.EnvironmentVariables["DIFFCUT_NW_ROOT"])==Path.GetFullPath(root),"shared NW.js gets delta worker setting");
                File.Delete(Path.Combine(js,"cgt-delta.js"));
                File.WriteAllText(Path.Combine(root,".diffcut-loader"),"");
                var home=Path.Combine(Library.Base,"rpg");Directory.CreateDirectory(Path.Combine(home,"cgt-png"));
                File.WriteAllText(Path.Combine(home,"delta-bridge.js"),"");File.WriteAllText(Path.Combine(home,"cgt-png/png.js"),"");
                var external=Game.Read(exe).LaunchInfo(null,3,true);
                Check(external.EnvironmentVariables[direct]==(engine=="MV"?"1":null),"external bridge enables RGBA direct only for MV");
                Check(external.EnvironmentVariables[env]=="3" && external.EnvironmentVariables["DIFFCUT_RPG_HOME"]==home,"external bridge receives delta worker setting");
            }
        } finally {Environment.SetEnvironmentVariable(env,previous);Environment.SetEnvironmentVariable(direct,previousDirect);}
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
                var cache=(TextBox)d.Controls["RuntimeLibraryPath"];
                Check(cache.Visible && !cache.ReadOnly && cache.Text==Library.RuntimeFolder,"runtime display");
                if(reset)Button(d,"恢复默认").PerformClick();
                else cache.Text="custom-runtime";
                using(var capture=new Bitmap(d.Width,d.Height)) {
                    d.DrawToBitmap(capture,new Rectangle(Point.Empty,capture.Size));
                    capture.Save("runtime-settings.png");
                }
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
            var group=Button(d,"压缩参数");var launch=Button(d,"启动器");var perf=Button(d,"性能");
            var children=new[]{Button(d,"RPG Maker"),Button(d,"Unity"),Button(d,"RPG 音频"),Button(d,"其他")};
            int compact=perf.Top;
            Check(children.All(b=>!b.Visible) && group.Font.Equals(launch.Font) && group.Font.Equals(perf.Font),"compression starts collapsed with top-level font");
            group.PerformClick();
            Check(children.All(b=>b.Visible && b.Top>=group.Bottom) && perf.Top>compact,"compression expands only on click");
            children[3].PerformClick();
            var ntfs=Current(d);
            Check(ntfs.Text=="auto" && ntfs.Name=="NtfsCompression","NTFS default");
            await Choose(ntfs,0);Check(ntfs.Text=="开启","NTFS enabled");
            Button(d,"重置此页").PerformClick();Check(ntfs.Text=="auto","NTFS reset");
            await Choose(ntfs,2);Check(ntfs.Text=="关闭","NTFS disabled");
            group.PerformClick();
            Check(children.All(b=>!b.Visible) && perf.Top==compact && Current(d)==d.Controls.OfType<Pick>().Single(x=>x.Visible),"compression collapses cleanly");
            group.PerformClick();
            foreach(var page in new[]{"RPG Maker","Unity","启动器"}) {
                Console.WriteLine("Clicking: "+page);Button(d,page).PerformClick();
                var p=d.Controls.OfType<Pick>().Single(x=>x.Visible && x.Name!="WebP");
                var bundles=(CheckBox)d.Controls["WithBundles"];
                Check(bundles.Visible==(page=="Unity"),"Bundle checkbox page");
                if(page=="Unity") {
                    Check(bundles.Checked,"Bundle enabled by default");
                    ((CheckBox)d.Controls["UnityDiff"]).AccessibilityObject.DoDefaultAction();
                    bundles.Checked=false;Button(d,"重置此页").PerformClick();
                    Check(bundles.Checked && p.SelectedIndex==0 && !((CheckBox)d.Controls["UnityDiff"]).Checked,"Unity reset defaults");bundles.Checked=true;
                }
                if(page=="RPG Maker") {
                    var w=(Pick)d.Controls.Find("WebP",true).Single();
                    var m=(NumericUpDown)d.Controls.Find("WebPMethod",true).Single();var q=(NumericUpDown)d.Controls.Find("WebPQuality",true).Single();
                    Check(w.SelectedIndex==1 && m.Enabled && q.Enabled && m.Value==6 && q.Value==92,"WebP defaults");
                    for(int i=0;i<=2;i++){await Choose(w,i);Check(m.Enabled==(i>0) && q.Enabled==(i>0),"WebP toggle");}
                    m.Value=0;q.Value=97;Button(d,"重置此页").PerformClick();
                    Check(w.SelectedIndex==1 && m.Enabled && m.Value==6 && q.Value==92,"WebP reset");
                    await Choose(w,2);m.Value=0;q.Value=97;
                }
                for(int n=0;n<(page=="启动器"?3:4);n++) {
                    await Choose(p,n);
                    if(page=="Unity")Check(d.Controls.OfType<NumericUpDown>().Where(c=>c.Visible).All(c=>c.Enabled==(c.Maximum==16 || n>=2)),"Crunch controls");
                }
                await Choose(p,-1);
            }
            var launcher=Button(d,"启动器");var performance=Button(d,"性能");
            var compression=new[]{Button(d,"RPG Maker"),Button(d,"Unity"),Button(d,"RPG 音频"),Button(d,"其他")};
            Check(compression.All(b=>b.Left>launcher.Left && b.Top>=launcher.Bottom && b.Bottom<=performance.Top),"compression tabs form an indented group");
            Check(compression.Zip(compression.Skip(1),(a,b)=>a.Bottom<=b.Top).All(x=>x),"compression tabs do not overlap");
            Button(d,"RPG 音频").PerformClick();
            var enabled=(CheckBox)d.Controls["AudioEnabled"];var audio=Current(d);
            Check(!enabled.Checked && !audio.Enabled && audio.SelectedIndex==6 && audio.Text.StartsWith("Q7"),"audio default off, Q7");
            enabled.Checked=true;
            for(int i=0;i<9;i++) {await Choose(audio,i);Check(audio.Text.StartsWith("Q"+(i+1)),"audio quality");}
            enabled.Checked=false;Check(!audio.Enabled,"audio disabled");
            Button(d,"重置此页").PerformClick();Check(!enabled.Checked && !audio.Enabled && audio.SelectedIndex==6,"audio reset");
            enabled.Checked=true;await Choose(audio,1);enabled.Checked=false;
            var count=(Pick)d.Controls["DeltaWorkers"];
            var direct=(CheckBox)d.Controls["DeltaDirect"];
            Check(!count.Visible && !direct.Visible,"performance settings hidden on other pages");
            Button(d,"性能").PerformClick();
            Check(Current(d)==count && count.SelectedIndex==2 && direct.Visible && !direct.Checked,"default performance settings shown");
            for(int i=0;i<=4;i++)await Choose(count,i);
            direct.Checked=true;
            Button(d,"重置此页").PerformClick();Check(count.SelectedIndex==2 && !direct.Checked,"performance options reset");
            await Choose(count,0);direct.Checked=true;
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
