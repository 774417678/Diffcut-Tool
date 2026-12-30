using System;
using System.Collections.Generic;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class Library {
    Ink ink;
    Button welcome;
    TileButton themeButton;
    readonly CheckBox unityDiff=new CheckBox {Name="UnityDiff",Text="图片差分",BackColor=Color.Transparent,Cursor=Cursors.Hand};
    Game sizeGame;
    string sizeLabel;
    System.Threading.CancellationTokenSource measuring;
    readonly Font heading=Ink.Type(18,true), heroFont=Ink.Type(28,true), brand=Ink.Type(23,true), small=Ink.Type(13), nameFont=Ink.Type(15,true);
    readonly Image portrait=ReadPortrait();
    readonly Dictionary<string,Bitmap> avatars=new Dictionary<string,Bitmap>(Paths);
    readonly Dictionary<string,object> loading=new Dictionary<string,object>(Paths);
    readonly System.Threading.SemaphoreSlim slots=new System.Threading.SemaphoreSlim(3);
    readonly ToolTip tip=new ToolTip();
    [DllImport("user32.dll",CharSet=CharSet.Unicode)] static extern IntPtr SendMessage(IntPtr h,int msg,IntPtr w,string value);
    static Image ReadPortrait() {
        using(var stream=typeof(Library).Assembly.GetManifestResourceStream("Mascot.png"))
        using(var image=Image.FromStream(stream)) return new Bitmap(image);
    }
    TileButton ButtonAt(string label,int x,int y,int w,Action action,string style="normal",string glyph=null,int h=39) {
        return Put(new TileButton(label,style,glyph,delegate {
            try {action();} catch(Exception ex) {Error(ex.Message);}
        }) {Colors=ink,OnBanner=y==218,OnPaper=y>=302},x,y,w,h);
    }
    void ApplyTheme(bool force) {
        bool night=Ink.Dark(storage.theme);
        if (!force && ink!=null && ink.Night==night)return;
        ink=new Ink(night);
        themeButton.Glyph=night?"moon":"sun";
        themeButton.Text=storage.theme=="system"?"跟随系统":night?"黑夜":"白天";
        themeButton.AccessibleName=night?"切换到白天":"切换到黑夜";
        tip.SetToolTip(themeButton,themeButton.AccessibleName+"，可在设置中恢复跟随系统");
        ink.Apply(this); BindProfiles();
        if(assistant!=null)assistant.Theme(ink);
    }
    void ToggleTheme() {
        string previous=storage.theme;
        storage.theme=ink.Night?"light":"dark";
        try {storage.Save();}
        catch {storage.theme=previous;throw;}
        ApplyTheme(true);
    }
    void BuildSurface() {
        ink=new Ink(Ink.Dark(storage.theme));
        ButtonAt("局域网裁剪",314,19,122,()=>LanHost.Open(true),"quiet");
        announcements=ButtonAt("公告",440,19,88,OpenAnnouncements,"quiet","bell");
        announcements.Name="Announcements";
        feed=AnnouncementFeed.Cached(AnnouncementPath);
        newsState=feed==null?"尚未刷新":"本地缓存";
        DisplayNews();
        themeButton=ButtonAt("",532,19,110,ToggleTheme,"quiet");
        themeButton.Name="ToggleTheme";
        locations=ButtonAt("设置",646,19,92,ChooseSettings,"quiet","settings");
        ButtonAt("打开游戏库",750,19,135,OpenLibrary,"normal","folder");
        ButtonAt("添加游戏",896,19,161,PickFolder,"primary","plus");
        search.Tag="input";search.BorderStyle=BorderStyle.None;
        search.HandleCreated+=(s,e)=>SendMessage(search.Handle,0x1501,(IntPtr)1,"搜索名称、引擎或格式");
        Put(search,76,143,230,24);search.TextChanged+=(s,e)=>DrawLibrary();
        foreach(var box in new[]{list,jobs}) {
            box.IntegralHeight=false;box.BorderStyle=BorderStyle.None;
            box.DrawMode=DrawMode.OwnerDrawFixed; box.Cursor=Cursors.Hand;
        }
        BuildLibraryActions();
        list.ItemHeight=68;list.DrawItem+=DrawGame;Put(list,37,181,288,392);
        Put(profileBar,24,594,314,76);
        profileBar.Picked+=SwitchProfile; profileBar.SaveRequested+=SaveProfile;
        list.SelectedIndexChanged+=(s,e)=>{if(!changingSelection){list.Invalidate();ShowSelection();}};
        list.MouseDoubleClick+=(s,e)=>{if(e.Button==MouseButtons.Left && list.IndexFromPoint(e.Location)>=0 && storage.doubleClick && play.Enabled)Play();};
        renameGame=ButtonAt("修改名称",653,142,94,EditGameName,"active",null,32);
        renameGame.OnBanner=true;
        tip.SetToolTip(renameGame,"F2 · 只修改显示名，不更改游戏目录");
        list.KeyDown+=(s,e)=>{
            if(e.KeyCode==Keys.Enter && play.Enabled){e.Handled=true;Play();}
            if(e.KeyCode==Keys.F2 && list.SelectedIndices.Count==1){e.SuppressKeyPress=true;renameGame.PerformClick();}
        };
        welcome=ButtonAt("选择游戏文件夹",385,218,171,PickFolder,"primary","folder",44);
        play=ButtonAt("启动游戏",381,218,104,Play,"primary","play",44);
        shortcut=ButtonAt("生成快捷方式",491,218,113,CreateLaunchShortcut,"normal",null,44);
        shortcut.Name="QuickLaunchShortcut";
        folder=ButtonAt("游戏目录",610,218,96,()=>OpenFolder(((Game)list.SelectedItem).Root),"normal","folder",44);
        repack=ButtonAt("重打包",712,218,88,RepackGame,"normal",null,44);
        tip.SetToolTip(repack,"从库内 Unity 游戏生成加载更快的副本，无需原始目录");
        translation=ButtonAt("加载翻译",712,218,88,ManageTranslation,"normal",null,44);
        tip.SetToolTip(shortcut,"在游戏目录生成随目录移动的启动脚本；双击直接启动游戏");
        editArt=ButtonAt("更换图标",renameGame.Left,103,renameGame.Width,EditIcon,"active",null,32);
        editArt.OnBanner=true;
        tip.SetToolTip(editArt,"选择本地图片，或恢复游戏原有图标");
        diskButton=ButtonAt("磁盘压缩 ▾",900,218,104,OpenDiskMenu,"normal",null,44);
        diskButton.Name="DiskCompression";
        tip.SetToolTip(diskButton,"NTFS / LZX 压缩、解除和体积刷新");
        export=ButtonAt("导出游戏",806,218,88,ExportGame,"normal",null,44);
        enableCompression=ButtonAt("启用压缩",755,142,94,EnableCompression,"active",null,32);
        ((TileButton)enableCompression).OnBanner=true;
        tip.SetToolTip(enableCompression,"重新检测可用的压缩方案。也可在磁盘压缩中为当前游戏单独设置。");
        restore=ButtonAt("恢复运行库",873,103,102,RestoreRuntime,"active",null,32);
        ((TileButton)restore).OnBanner=true;
        tip.SetToolTip(export,"导出到新目录，合回运行库或完全还原游戏结构");
        tip.SetToolTip(translation,"为选中的 MV/MZ 游戏导入、替换或停用本地 JSON 译表");
        tip.SetToolTip(restore,"恢复本地运行库");
        jobs.ItemHeight=37;jobs.DisplayMember="QueueLabel";jobs.DrawItem+=DrawJob;
        Put(jobs,376,363,660,74);jobs.SelectedIndexChanged+=(s,e)=>{jobs.Invalidate();ShowSelection();};
        compress=ButtonAt("处理选中",378,456,133,()=>RunQueue(false,false),"primary");
        runAll=ButtonAt("处理全部",520,456,130,()=>RunQueue(false,true));
        copy=ButtonAt("原样加入",661,456,125,()=>RunQueue(true,false));
        discard=ButtonAt("移出队列",916,456,118,Discard,"quiet");
        stop=ButtonAt("中断处理",895,456,139,Interrupt,"active");
        tip.SetToolTip(stop,"停止当前任务及本批后续任务，保留已完成的副本");
        preview=ButtonAt("预估体积",928,314,108,()=>RunQueue(false,false,true));
        Put(unityDiff,818,317,100,34);
        Put(codec,568,315,235,37); Put(rpg,739,315,158,37);Put(share,913,317,123,34);
        share.Checked=storage.share;codec.SelectedIndex=storage.unity;unityDiff.Checked=storage.unityDiff;codec.SetLosslessOnly(unityDiff.Checked);rpg.SelectedIndex=Array.IndexOf(Presets.Levels,storage.level);
        Presets.UnityWarnings(this,codec,unityDiff);
        codec.Changed=()=>jobs.Invalidate();
        unityDiff.CheckedChanged+=(s,e)=>{
            codec.SetLosslessOnly(unityDiff.Checked);
            jobs.Invalidate();ShowSelection();
        };
        tip.SetToolTip(unityDiff,"本窗口的 Unity 任务共用。仅无损，自动包含 Bundle，差分运行需 WinFsp x64。默认值在设置中修改。");
        tip.SetToolTip(share,"仅从自己的 MV/MZ 游戏提取运行库（测试）");
        foreach(Control picker in new Control[]{rpg,codec})tip.SetToolTip(picker,"本次窗口内的同引擎任务共用，默认值请在设置中修改");
        progress.Style=ProgressBarStyle.Marquee;progress.Visible=false;Put(progress,534,557,394,5);
        log.Multiline=true;log.ReadOnly=true;log.ScrollBars=ScrollBars.Vertical;log.BorderStyle=BorderStyle.None;
        log.Tag="dim";log.Font=small;Put(log,381,584,653,70);
        log.Text="启动器已就绪。\r\n";LogStorage();ApplyTheme(true);
    }
    protected override void Dispose(bool disposing) {
        if (disposing) {
            StopMeasure();
            if(diskMenu!=null){diskMenu.Dispose();diskMenu=null;}
            foreach(var i in avatars.Values)if(i!=null)i.Dispose();avatars.Clear();
            gameMenu.Dispose();portrait.Dispose();tip.Dispose();heading.Dispose();brand.Dispose();heroFont.Dispose();small.Dispose();nameFont.Dispose();
        }
        base.Dispose(disposing);
    }
    void TrimArt() {
        var keys=new HashSet<string>(games.Select(x=>x.exe),Paths);
        foreach(var k in avatars.Keys.Where(k=>!keys.Contains(k)).ToArray()) {
            if(avatars[k]!=null)avatars[k].Dispose(); avatars.Remove(k);
        }
    }
    // Request only the rows actually painted, with at most three concurrent resource reads.
    async void LoadArt(Game game) {
        if (loading.ContainsKey(game.exe))return;
        var request=new object();loading[game.exe]=request;
        object active;
        await slots.WaitAsync();
        try {
            if (IsDisposed || !games.Contains(game))return;
            var image=await Task.Run(()=>GameArt.Read(game));
            if (IsDisposed || !games.Contains(game) || !loading.TryGetValue(game.exe,out active) || active!=request) { if(image!=null)image.Dispose();return; }
            avatars.Add(game.exe,image);
        } finally {
            if(loading.TryGetValue(game.exe,out active) && active==request)loading.Remove(game.exe);
            slots.Release();
            if(!IsDisposed) {list.Invalidate();Invalidate(new Rectangle(356,78,700,208));}
        }
    }
    void Avatar(Graphics g,Game game,int x,int y,int edge) {
        Bitmap image;
        if (!avatars.TryGetValue(game.exe,out image))LoadArt(game);
        Ink.Fill(g,ink.Field,new Rectangle(x,y,edge,edge),edge/4);
        if(image!=null) {
            int inset=edge>48?6:4;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(image,x+inset,y+inset,edge-inset*2,edge-inset*2);
        } else {
            string initial=String.IsNullOrWhiteSpace(game.name)?"?":System.Globalization.StringInfo.GetNextTextElement(game.name.Trim());
            Ink.Write(g,initial,heading,new Rectangle(x,y,edge,edge),ink.Violet,true);
        }
    }
    void DrawGame(object sender,DrawItemEventArgs e) {
        if(e.Index<0 || e.Index>=list.Items.Count)return;
        Game game=(Game)list.Items[e.Index];var g=e.Graphics;var r=e.Bounds;
        bool active=list.GetSelected(e.Index);g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var b=new SolidBrush(ink.Paper))g.FillRectangle(b,r);
        if(active)Ink.Fill(g,ink.Tint,new Rectangle(0,r.Y+2,r.Width-2,64),12);
        Avatar(g,game,11,r.Y+12,44);
        Ink.Write(g,game.DisplayName,nameFont,new Rectangle(68,r.Y+9,r.Width-83,25),ink.Text);
        Ink.Write(g,game.engine+"   ·   "+game.DisplayKind,small,new Rectangle(68,r.Y+34,r.Width-83,23),active?ink.Violet:ink.Muted);
    }
    void DrawJob(object sender,DrawItemEventArgs e) {
        if(e.Index<0 || e.Index>=jobs.Items.Count)return;
        Game game=(Game)jobs.Items[e.Index];var g=e.Graphics;var r=e.Bounds;g.SmoothingMode=SmoothingMode.AntiAlias;
        using(var b=new SolidBrush(ink.Paper))g.FillRectangle(b,r);
        if(e.Index==jobs.SelectedIndex)Ink.Fill(g,ink.Tint,new Rectangle(0,r.Y+1,r.Width-2,35),9);
        Ink.Write(g,(e.Index+1).ToString("00"),small,new Rectangle(13,r.Y,40,37),ink.Violet);
        string label=JobLabel(game);
        int width=Math.Max(123,TextRenderer.MeasureText(label,small).Width+12);
        Ink.Write(g,game.Title,Font,new Rectangle(54,r.Y,r.Width-width-80,37),ink.Text);
        Ink.Write(g,label,small,new Rectangle(r.Width-width-11,r.Y,width,37),ink.Muted,true);
    }
    internal string JobLabel(Game game) {
        var plan=PlanFor(game);
        string disk=plan.Lzx?"LZX":plan.Ntfs?"NTFS":"";
        if(!plan.Engine)return game.engine+(" · "+(disk==""?"原样":disk));
        if(game.engine=="Godot") {
            bool cut=activeBatch==null?storage.godotDiffcut:activeBatch.GodotDiffcut;
            bool webp=activeBatch==null?storage.godotWebpEnabled:activeBatch.GodotWebp;
            var media=activeBatch==null?new GodotMedia(storage):activeBatch.Media;
            return "Godot · "+media.Label(cut,webp)+(disk==""?"":" + "+disk);
        }
        if(game.engine=="Kirikiri")return "Kirikiri · LZ4"+((activeBatch==null?storage.kiriDelta:activeBatch.KiriDelta)?" + Diffcut":"")+
                ((activeBatch==null?storage.kiriAudioEnabled:activeBatch.KiriAudio)?" + 音频":"")+
                ((activeBatch==null?storage.kiriVideoEnabled:activeBatch.KiriVideo)?" + 视频":"")+(disk==""?"":" + "+disk);
        if((game.engine=="MV" || game.engine=="MZ" || game.IsRgss) && !(activeBatch==null?storage.rpgDiffcut:activeBatch.RpgDiffcut))
            return game.engine+" · 独立图片"+(disk==""?"":" + "+disk);
        if(game.engine!="Unity")return game.engine+(disk==""?"":" + "+disk);
        int option=activeBatch==null?codec.SelectedIndex:activeBatch.Codec;
        bool delta=activeBatch==null?unityDiff.Checked:activeBatch.UnityDiff;
        bool bundles=activeBatch==null?storage.withBundles:activeBatch.WithBundles;
        return "Unity · "+UnityLabelFor(option)+(delta?" · 图片差分":
            (option>1 && game.kind=="原版"?" + Crunch":"")+(bundles?" + Bundle":""))+(disk==""?"":" + "+disk);
    }
    void Hero(Graphics g) {
        var rect=new Rectangle(356,78,700,208); var state=g.Save();
        using(var clip=Ink.Box(rect,20))using(var sky=new LinearGradientBrush(rect,ink.Sky,ink.Dusk,8f)) {
            g.SetClip(clip,CombineMode.Intersect);g.FillRectangle(sky,rect);
            using(var line=new Pen(Color.FromArgb(116,Color.White),1)) {
                g.DrawEllipse(line,768,42,298,298);g.DrawEllipse(line,778,52,278,278);
                g.DrawBezier(line,555,295,799,282,746,50,1138,153);
            }
            using(var orb=new SolidBrush(Color.FromArgb(ink.Night?34:84,Color.White)))g.FillEllipse(orb,798,72,238,238);
            Ink.Star(g,758,121,11,ink.Gold);Ink.Star(g,740,138,5,Color.White);
            Ink.Star(g,1015,114,8,Color.White);Ink.Star(g,1027,129,4,ink.Gold);
            Ink.Star(g,710,190,6,Color.White);Ink.Star(g,791,170,4,ink.Gold);
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.DrawImage(portrait,797,87,233,200);
        }
        g.Restore(state);
        var game=list.SelectedItem as Game;
        if(list.SelectedIndices.Count>1) {
            Ink.Write(g,"已选择 "+list.SelectedIndices.Count+" 个游戏",heroFont,new Rectangle(384,112,380,45),ink.Text);
            Ink.Write(g,"Ctrl 增减选择，Shift 选择连续范围",Font,new Rectangle(386,159,390,32),ink.Muted);
        } else if(game==null && list.Items.Count>0) {
            Ink.Write(g,"请选择游戏",heroFont,new Rectangle(384,112,380,45),ink.Text);
            Ink.Write(g,"按 Ctrl+A 全选，或点击左侧游戏",Font,new Rectangle(386,159,390,32),ink.Muted);
        } else if(game==null) {
            Ink.Star(g,394,117,9,ink.Violet);
            Ink.Write(g,"D I F F C U T   /   L I B R A R Y",small,new Rectangle(413,104,320,26),ink.Violet);
            Ink.Write(g,games.Count==0?"欢迎来到游戏库":"没有匹配的游戏",heroFont,new Rectangle(384,134,390,43),ink.Text);
            Ink.Write(g,games.Count==0?"拖入游戏目录或 EXE，创建你的第一个副本。":"试试游戏名称、引擎或格式。",Font,new Rectangle(386,178,380,25),ink.Muted);
        } else {
            Avatar(g,game,385,110,62);
            Ink.Write(g,game.engine+"   /   "+game.DisplayKind,small,new Rectangle(464,108,186,24),ink.Violet);
            Ink.Write(g,game.Title,heroFont,new Rectangle(462,133,185,42),ink.Text);
            string route=game.Shared?"公共 NW.js":game.Route();
            Ink.Write(g,"启动入口    "+route,Font,new Rectangle(386,181,264,24),ink.Muted);
            if(diskStatus.Length>0){
                Ink.Fill(g,ink.Paper,new Rectangle(650,181,170,25),10);
                Ink.Write(g,diskStatus,small,new Rectangle(655,181,160,25),ink.Violet,true);
            }
            DrawCompressionBar(g,measuredRatio);
        }
    }
    void DrawCompressionBar(Graphics g,double? ratio) {
        var row=new Rectangle(380,265,614,17);
        Ink.Fill(g,Color.FromArgb(205,ink.Night?Color.FromArgb(30,25,46):Color.FromArgb(249,245,255)),row,8);
        Ink.Write(g,"体积   "+sizeLabel,small,new Rectangle(390,265,254,17),ink.Text);
        const int x=648, y=267, width=257, height=13, skew=4, cells=10;
        var frame=new[]{new Point(x+skew,y),new Point(x+width,y),new Point(x+width-skew,y+height),new Point(x,y+height)};
        using(var recess=new SolidBrush(Color.FromArgb(38,30,52)))g.FillPolygon(recess,frame);
        using(var rim=new Pen(Color.FromArgb(224,186,113)))g.DrawPolygon(rim,frame);
        var tint=ratio.HasValue?CompressionRatio.Tint(ratio.Value):Color.Transparent;
        double remaining=Math.Min(100,Math.Max(0,ratio.GetValueOrDefault()));
        for(int i=0;i<cells;i++) {
            int left=x+3+(width-10)*i/cells, right=x+3+(width-10)*(i+1)/cells-2;
            var cell=new[]{new Point(left+skew,y+2),new Point(right+skew,y+2),new Point(right,y+height-2),new Point(left,y+height-2)};
            using(var empty=new SolidBrush(Color.FromArgb(83,70,100)))g.FillPolygon(empty,cell);
            var amount=Math.Min(1,Math.Max(0,remaining*cells/100-i));
            int filled=(int)Math.Round((right-left)*amount);
            if(filled==0)continue;
            cell[1].X=left+skew+filled;cell[2].X=left+filled;
            using(var shine=new LinearGradientBrush(new Rectangle(left,y+2,right-left+skew,height-4),
                ControlPaint.Light(tint,0.28f),ControlPaint.Dark(tint,0.12f),LinearGradientMode.Vertical))g.FillPolygon(shine,cell);
        }
        Ink.Write(g,ratio.HasValue?ratio.Value.ToString("0.#")+"%":"—",small,new Rectangle(912,265,75,17),ink.Text,true);
    }
    void Section(Graphics g,string text,string glyph,int x,int y,string count=null) {
        Ink.Glyph(g,glyph,x+9,y+16,ink.Violet);
        Ink.Write(g,text,heading,new Rectangle(x+28,y,135,32),ink.Text);
        if(count==null)return;
        int left=x+39+TextRenderer.MeasureText(text,heading,Size.Empty,TextFormatFlags.NoPadding).Width;
        int width=Math.Max(30,TextRenderer.MeasureText(count,small).Width+9);
        Ink.Fill(g,ink.Tint,new Rectangle(left,y+5,width,23),10);
        Ink.Write(g,count,small,new Rectangle(left,y+4,width,24),ink.Violet,true);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        base.OnPaintBackground(e);if(ink==null || welcome==null)return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        g.DrawIcon(Icon,new Rectangle(25,19,40,40));
        Ink.Write(g,"Diffcut Tool",brand,new Rectangle(76,17,146,42),ink.Text);
        if(!Controls.ContainsKey("NewRelease")) Ink.Write(g,"v"+UpdateCheck.Display,small,new Rectangle(226,21,110,37),ink.Muted);
        foreach(var r in new[]{new Rectangle(24,78,314,504),new Rectangle(356,302,700,214),new Rectangle(356,532,700,138)})
            Ink.Fill(g,ink.Paper,r,18,ink.Line);
        Section(g,"游戏库","book",46,92,list.SelectedIndices.Count>1?null:search.TextLength==0?games.Count.ToString():list.Items.Count+" / "+games.Count);
        Ink.Fill(g,ink.Field,new Rectangle(42,134,278,37),10);Ink.Glyph(g,"search",60,153,ink.Muted);
        if(list.Items.Count==0) {
            using(var line=new Pen(ink.Violet,2.2f){LineJoin=LineJoin.Round,StartCap=LineCap.Round,EndCap=LineCap.Round}) {
                g.DrawLines(line,new[]{new Point(147,355),new Point(148,327),new Point(164,339),new Point(196,339),new Point(212,327),new Point(213,355)});
                g.DrawBezier(line,147,355,134,398,226,398,213,355);
                g.DrawLine(line,166,359,166,364);g.DrawLine(line,194,359,194,364);
            }
            Ink.Star(g,180,367,5,ink.Gold);Ink.Star(g,227,335,6,ink.Gold);Ink.Star(g,131,375,5,ink.Violet);
            Ink.Write(g,games.Count==0?"还没有游戏":"没有搜索结果",nameFont,new Rectangle(38,404,286,26),ink.Text,true);
            Ink.Write(g,games.Count==0?"入库后，游戏和图标会出现在这里":"换个关键词试试",small,new Rectangle(38,433,286,25),ink.Muted,true);
        }
        if(g.VisibleClipBounds.IntersectsWith(new Rectangle(356,78,700,208)))Hero(g);
        Section(g,"处理队列","stack",380,317,queue.Count.ToString());
        if(queue.Count==0) {
            var rect=new Rectangle(378,364,656,130);
            Ink.Fill(g,ink.Field,rect,13);
            using(var outline=Ink.Box(rect,13))using(var p=new Pen(ink.Line,1.6f){DashStyle=DashStyle.Dash})g.DrawPath(p,outline);
            Ink.Glyph(g,"drop",706,397,ink.Violet);
            Ink.Write(g,"将游戏文件夹或主程序拖到这里",nameFont,new Rectangle(384,413,644,28),ink.Text,true);
            Ink.Write(g,"可一次添加多个游戏，处理时不会修改原版",small,new Rectangle(384,444,644,25),ink.Muted,true);
        }
        Section(g,"运行日志","log",380,543);
        using(var dot=new SolidBrush(busy?ink.Gold:ink.Violet))g.FillEllipse(dot,960,556,8,8);
        Ink.Write(g,busy?"处理中":launching!=0?"启动中":"就绪",small,new Rectangle(977,546,64,26),ink.Muted);
    }
}
