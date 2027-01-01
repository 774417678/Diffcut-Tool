using System;
using System.IO;
using System.Windows.Forms;
using System.Drawing;
using System.Linq;
using System.Collections.Generic;
using System.Web.Script.Serialization;
class UnifiedTests {
    static int count;
    internal static void Verify(bool ok,string name){if(!ok)throw new Exception(name);count++;}
    [STAThread] static int Main(){
        try {
            Application.EnableVisualStyles();Application.SetCompatibleTextRenderingDefault(false);
            Application.SetUnhandledExceptionMode(UnhandledExceptionMode.ThrowException);
            Directory.SetCurrentDirectory(Library.Base);
            if(!File.Exists("legacy.json") || File.Exists("Diffcut Tool.exe"))throw new Exception("Isolated fixture only");
            var json=new JavaScriptSerializer();
            var s=json.Deserialize<StoragePaths>(File.ReadAllText("legacy.json"));s.Normalize();CompressionProfiles.Open(s);
            Verify(s.godotLossyQuality==72 && s.profiles.entries.All(p=>p.Read().godotLossyQuality==72),"legacy config");
            s.game="game";s.runtime="runtime";
            foreach(int v in new[]{-1,0,101}){var t=s.Draft();t.godotLossyQuality=v;t.Normalize();Verify(t.godotLossyQuality==72,"invalid quality");}
            using(var d=new SettingsDialog(s)){d.RunChecks(s);}
            using(var d=new SettingsDialog(s,false,true)){d.CheckRepack();}
            foreach(var p in new[]{s.profiles.entries[1],s.profiles.lan})using(var d=new SettingsDialog(p.Read(),false,false,p)){d.CheckEditor(p.id=="lan");}
            Console.WriteLine("PASS: "+count+" checks");return 0;
        }catch(Exception e){Console.WriteLine(e.ToString());return 1;}
    }
}
public partial class Library {
    internal static void CheckBatch(StoragePaths value){
        storage=value.Draft();var b=new Batch(null,System.Threading.CancellationToken.None,false,null,true);
        storage.godotLossyQuality=99;
        var label=b.Media.Label(b.GodotDiffcut,b.GodotWebp,true);
        UnifiedTests.Verify(label.Contains("有损 Q61")== (value.godotLossy && value.godotWebpEnabled) && label.Contains("Q61")==value.godotLossy,"queue label");
        UnifiedTests.Verify(b.GodotLossy==value.godotLossy && b.GodotLossyQuality==value.godotLossyQuality && b.GodotWebp==value.godotWebpEnabled,"queue snapshot");
    }
}
internal sealed partial class SettingsDialog {
    void Assert(bool ok,string label){UnifiedTests.Verify(ok,label);}
    void StartTest(){StartPosition=FormStartPosition.Manual;Location=new Point(-3000,100);Show();Application.DoEvents();}
    void Snap(string name){Application.DoEvents();using(var b=new Bitmap(Width,Height)){DrawToBitmap(b,new Rectangle(0,0,Width,Height));b.Save(name+".png",System.Drawing.Imaging.ImageFormat.Png);}}
    void Grid(int n){
        SelectPage(n);Application.DoEvents();var p=pages[n];
        Assert(p.Visible && children.Count(i=>pages[i].Visible)==1,"one visible sheet "+n);
        Assert(!p.Viewport.HorizontalScroll.Visible && p.Viewport.Bottom<ClientSize.Height-65,"viewport "+n);
        var visible=p.Controls.Cast<Control>().Where(c=>c.Visible).ToArray();
        Assert(visible.Length>0,"empty page");
        foreach(var c in visible){
            Assert(c.Right<=p.Width && c.Bottom<=p.Height && c.Top>=0,"bounds "+c.Name);
            Assert(!visible.Any(o=>o!=c && c.Bounds.IntersectsWith(o.Bounds)),"overlap "+c.Name);
            if(c is Pick)Assert(c.Left==263 && TextRenderer.MeasureText(c.Text,c.Font,Size.Empty,TextFormatFlags.NoPadding).Width<=c.Width-39,"choice clipped: "+c.Text);
            if(c is NumericUpDown)Assert(c.Left==364 && c.BackColor==ink.Field,"number "+c.Name);
        }
        ScrollRpg(-10000);Application.DoEvents();Assert(p.Bottom<=p.Viewport.ClientSize.Height,"end "+n);
        ScrollRpg(10000);Application.DoEvents();Assert(p.Top==0,"top "+n);
    }
    internal void RunChecks(StoragePaths s){
        StartTest();ToggleCompression();var read=ReadControls();
        foreach(var f in typeof(StoragePaths).GetProperties().Where(p=>p.CanWrite && p.Name!="profiles" && p.Name!="game" && p.Name!="runtime"))
            Assert(Object.Equals(f.GetValue(s,null),f.GetValue(read,null)),"old config changed: "+f.Name);
        foreach(var id in children){Grid(id);Snap("page"+id);}
        SelectPage(3);godotWebpQuality.Value=84;godotWebpMethod.Value=3;godotLossyQuality.Value=61;
        for(int i=0;i<4;i++){
            bool lossless=(i&1)!=0,lossy=(i&2)!=0;
            var prior=ReadControls();prior.godotWebpEnabled=lossless;prior.godotLossy=lossy;LoadPage(prior,3);Grid(3);
            Assert(godotWebpMethod.Visible==lossless && godotWebpQuality.Visible==lossless && godotImageFormat.SelectedIndex==i && godotWebpQuality.Enabled==lossless && godotLossyQuality.Visible==lossy && godotWebpMethod.Enabled==lossless,"format "+i);
            var a=ReadControls();Assert(a.godotWebpEnabled==lossless && a.godotLossy==lossy && a.godotLossyQuality==61 && a.godotWebpQuality==84 && a.godotWebpMethod==3,"independent fields");
            var cfg=new Dictionary<string,object>{{"action","compact"},{"use_settings",true}};Library.ApplyGodotSettings(cfg,a);
            Assert((int)cfg["lossy_ctex"]==(lossy?61:0) && (bool)cfg["webp"]==lossless && (int)cfg["webp_quality"]==84 && (int)cfg["webp_method"]==3,"command mode "+i);
            File.WriteAllText("mode"+i+".json",new JavaScriptSerializer().Serialize(cfg));
            cfg["use_settings"]=true;cfg["lossy_ctex"]=49;Library.ApplyGodotSettings(cfg,a);Assert((int)cfg["lossy_ctex"]==49,"CLI override");
            Library.CheckBatch(a);
            cfg["path"]="sample.pck";Assert(Library.GodotWorker(cfg)=="rpg/godot_lab.py" && cfg.ContainsKey("lossy_ctex"),"standalone route");
            cfg["path"]="sample.exe";Assert(Library.GodotWorker(cfg)=="rpg/godot_pck.py" && !cfg.ContainsKey("lossy_ctex"),"embedded route");
            a.game="game";a.runtime="runtime";CompressionProfiles.Open(a);a.Save();var t=StoragePaths.Load();
            Assert(t.godotLossyQuality==61 && t.godotLossy==lossy && t.godotWebpEnabled==lossless && t.profiles.Current.Read().godotLossyQuality==61,"saved file "+i);
        }
        Snap("mixed");ScrollRpg(-5000);Snap("mixedBottom");SelectPage(2);Assert(pages[2].Top==0,"independent scroll");SelectPage(3);Assert(pages[3].Top<0,"scroll retained");
        godotDiffcut.Checked=false;godotAudioEnabled.Checked=false;Assert(!optDelta.Enabled && !optExtraMP3.Enabled && godotLossyQuality.Enabled,"dependencies off");
        godotDiffcut.Checked=true;godotAudioEnabled.Checked=true;Assert(optDelta.Enabled && optExtraMP3.Enabled,"dependencies on");
        ResetPage();Assert(pages[3].Top==0 && godotLossyQuality.Value==72 && godotImageFormat.SelectedIndex==1,"reset");
        SelectPage(2);for(int i=0;i<4;i++){var a=s.Draft();a.unity=i;a.unityDiff=false;LoadPage(a,2);Assert(ReadControls().unity==i && quality.Enabled==(i>=2),"unity "+i);}
        unityDiff.Checked=true;Assert(!unityImage.Enabled && !quality.Enabled && !withBundles.Enabled && ReadControls().unity==1,"unity diff");
        SelectPage(7);kiriFormat.SelectedIndex=1;Assert(kiriLevel.Enabled && ReadControls().kiriHigh,"kiri hc");kiriFormat.SelectedIndex=0;Assert(!kiriLevel.Enabled && !ReadControls().kiriHigh,"kiri std");
        SelectPage(8);audioCodec.SelectedIndex=1;Grid(8);Assert(opusRate.Visible && !audioQuality.Visible,"opus");
        SelectPage(9);godotVideo.SelectedIndex=1;videoCodec.SelectedIndex=1;Grid(9);Assert(godotAv1Crf.Visible && hevcCrf.Visible && !av1Crf.Visible && !godotTheoraQuality.Visible,"av1 hevc");
        theme.SelectedIndex=1;foreach(int id in children)Grid(id);SelectPage(3);godotImageFormat.SelectedIndex=2;Snap("light");
        SelectPage(1);for(int i=0;i<5;i++){imageFormat.SelectedIndex=i;Assert(method.Visible==(i>=2) && webQuality.Visible==(i!=0) && method.Enabled==(i>=2) && webQuality.Enabled==(i!=0),"rpg "+i);}
        foreach(var p in s.profiles.entries){LoadProfile(p);var a=ReadControls();Assert(p.Matches(a),"profile "+p.id);}
        SelectPage(5);Assert(deltaReuse.Visible && !pages[3].Visible,"performance");
        SelectPage(11);Assert(!pages[1].Visible,"presets");
        SelectPage(3);godotImageFormat.SelectedIndex=3;godotLossyQuality.Value=54;
        SaveSettings();var saved=StoragePaths.Load();
        Assert(Result!=null && saved.godotLossyQuality==54 && saved.profiles.Current.Read().godotLossyQuality==54,"dialog save");
    }
    internal void CheckRepack(){StartTest();Grid(2);Assert(pages[2].Viewport.Left==39 && wheelRegistered && threads.Enabled,"repack");Snap("repack");}
    internal void CheckEditor(bool lan){StartTest();Grid(1);Assert(shared.Enabled!=lan,"sharing");if(lan){ResetPage();Assert(!shared.Checked && !shared.Enabled,"LAN reset");}Grid(8);Assert(godotRate.Visible!=lan,"LAN audio");Grid(9);Assert(godotVideo.Visible!=lan,"LAN video");if(!lan){Grid(2);unityDiff.Checked=!unityDiff.Checked;Assert(!threads.Enabled && !workers.Enabled && !godotWorkers.Enabled && !kiriWorkers.Enabled,"profile worker lock");}}
}
