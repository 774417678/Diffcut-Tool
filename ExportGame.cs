using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ExportDialog : Form {
    readonly RadioButton full, migrate, mtool;
    readonly CheckBox saves;
    readonly bool processed, rpg, rgss;
    internal string Mode { get { return rgss ? "full" : !processed ? "copy" : full.Checked ? "full" : mtool.Checked ? "mtool" : migrate!=null && migrate.Checked ? "dctool" : "keep"; } }
    internal bool IncludeSaves { get { return !rpg || saves.Checked; } }
    internal static bool NeedsRestore(Game game) {return game.kind=="Kiri LZ4" || game.kind=="RGSS" || game.kind=="Unity Delta";}
    internal static bool Rpg(Game game) {return (game.engine=="MV" || game.engine=="MZ") && game.kind!="RVF";}
    internal static bool Processed(Game game) {return Rpg(game) && (game.Shared || game.ProcessedRpg || game.Has(".diffcut-nw.json"));}
    internal ExportDialog(Game game,Ink ink):this(new[]{game},ink) {}
    internal ExportDialog(Game[] selected, Ink ink) {
        var game=selected[0];
        bool batch=selected.Length>1;
        Text=batch?"批量导出":"导出游戏"; Name="ExportDialog"; StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog; MinimizeBox=MaximizeBox=false;
        AutoScaleMode=AutoScaleMode.None; Font=Ink.Type(14);
        rgss=!batch && NeedsRestore(game);
        rpg=selected.Any(Rpg);
        processed=selected.Any(Processed);
        bool canMigrate=processed && selected.Where(Processed).All(g=>g.HasDelta);
        int height=processed?584:rpg?258:218;
        ClientSize=new Size(590,height);
        Note(batch?"已选择 "+selected.Length+" 个游戏  ·  Kiri 导出保留转码版，RGSS 和 Unity 差分自动还原":game.engine+"   /   "+game.name,20,"accent");
        if(rgss) {
            Note(game.kind=="Kiri LZ4"?"展开 XP3 和 PIMG，保留已转码的音视频，包含本地存档。":game.kind=="Unity Delta"?"完整还原 Unity 资源并导出独立运行版。":"还原 RGSS 资源并导出独立运行版，包含本地存档。",60,"dim");
        } else if(processed) {
            Note(batch?"以下选项仅作用于已处理的 MV/MZ 游戏，自动合并运行库。":"以下方式均包含游戏运行库（NW.js），无需另外复制公共库。",50,"accent");
            migrate=Option(ink,"DCTool","DCTool 版  ·  保留裁剪，不带差分加载组件",
                canMigrate?"在另一台电脑上用 DCTool 2.4.1 或更新版启动，不直接运行游戏 EXE。":"仅在所有已处理的 MV/MZ 游戏均有图片差分时可选。",86,canMigrate);
            Option(ink,"Keep","独立运行版  ·  保留裁剪，自带所需加载组件",
                "直接运行游戏 EXE，保留差分、WebP、音视频和译表加载功能。",156,true).Checked=true;
            mtool=Option(ink,"MTool","MTool 启动版  ·  保留裁剪和图片加载设置",
                "在 MTool 中选择导出的游戏 EXE。AV1 视频会核验 NW.js 兼容性。",226,true);
            full=Option(ink,"Full","完全还原游戏结构",
                "展开差分和 WebP 为 PNG，移除裁剪和外挂译表加载脚本。",296,true);
            Note("有损画质和音质无法恢复，参数记录随导出保留。",367,"accent");
            Note("请勿将有损压缩后的游戏进行分发。",392,"accent");
        } else {
            Note(batch?"每个游戏使用单独目录。请勿分发经过有损压缩的游戏。":"原样导出游戏文件，不进行压缩或格式转换。",60,"dim");
            if(!batch && game.Has("有损压缩参数.json"))Note("请勿将有损压缩后的游戏进行分发。",87,"accent");
        }
        if(rpg) {
            saves=new ExportSaveCard(ink) { Text="包含 MV/MZ 本地 save 存档（个人自用时勾选）",Name="Saves" };
            Add(saves,24,processed?431:height-140,540,38);
        }
        Note("请先关闭游戏。将在所选位置新建目录，不覆盖已有文件。",height-96,"dim");
        var cancel=new TileButton("取消","normal",null,()=>DialogResult=DialogResult.Cancel);
        var next=new TileButton("选择导出位置","primary",null,()=>DialogResult=DialogResult.OK);
        Add(cancel,296,height-60,104,40);Add(next,414,height-60,148,40);
        CancelButton=cancel;ink.Apply(this);Shown+=(s,e)=>ink.Apply(this);
    }
    RadioButton Option(Ink ink,string name,string title,string details,int y,bool enabled) {
        var option=new ExportModeCard(ink,details) {Name=name,Text=title,Enabled=enabled};
        Add(option,24,y,540,62);return option;
    }
    void Add(Control c,int x,int y,int w,int h) { c.SetBounds(x,y,w,h);Controls.Add(c); }
    void Note(string value,int y,string role) {
        Add(new Label {Text=value,Tag=role,UseMnemonic=false,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft},24,y,546,25);
    }
}

// Keep these controls as siblings to preserve native radio grouping and keyboard handling.
internal static class ExportCardPaint {
    internal static void Paint(Graphics g,Control c,Ink ink,bool checkBox,bool selected,bool focused,string details) {
        g.Clear(ink.Page);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Color border=focused || selected ? ink.Violet : ColorTranslator.FromHtml(ink.Night?"#56506A":"#C7BBD8");
        Ink.Fill(g,selected?ink.Tint:(ink.Night?ink.Field:ink.Paper),new Rectangle(1,1,c.Width-3,c.Height-3),12,border);
        if(focused) {
            using(var p=new Pen(ink.Violet) {DashStyle=DashStyle.Dash})
            using(var path=Ink.Box(new Rectangle(4,4,c.Width-9,c.Height-9),9))g.DrawPath(p,path);
        }
        Color label=c.Enabled?ink.Text:ink.Muted;
        Color indicator=selected?ink.Violet:ink.Muted;
        var icon=new Rectangle(15,details==null?(c.Height-14)/2:14,14,14);
        using(var p=new Pen(indicator,1.5f)) using(var b=new SolidBrush(indicator)) {
            if(checkBox) {
                g.DrawRectangle(p,icon);
                if(selected)g.DrawLines(p,new[]{new Point(icon.X+3,icon.Y+7),new Point(icon.X+6,icon.Y+10),new Point(icon.X+11,icon.Y+4)});
            } else {
                g.DrawEllipse(p,icon);
                if(selected)g.FillEllipse(b,icon.X+4,icon.Y+4,6,6);
            }
        }
        Ink.Write(g,c.Text,c.Font,new Rectangle(39,details==null?0:6,c.Width-52,details==null?c.Height:29),label);
        if(details!=null)Ink.Write(g,details,c.Font,new Rectangle(39,32,c.Width-52,23),ink.Muted);
    }
}
internal sealed class ExportModeCard : RadioButton {
    readonly Ink ink;readonly string details;
    internal ExportModeCard(Ink ink,string details) {
        this.ink=ink;this.details=details;AccessibleDescription=details;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e) {ExportCardPaint.Paint(e.Graphics,this,ink,false,Checked,Focused && ShowFocusCues,details);}
    protected override void OnCheckedChanged(EventArgs e) {base.OnCheckedChanged(e);Invalidate();}
    protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e);Invalidate();}
}
internal sealed class ExportSaveCard : CheckBox {
    readonly Ink ink;
    internal ExportSaveCard(Ink ink) {
        this.ink=ink;
        SetStyle(ControlStyles.UserPaint|ControlStyles.AllPaintingInWmPaint|ControlStyles.OptimizedDoubleBuffer,true);
        Cursor=Cursors.Hand;
    }
    protected override void OnPaint(PaintEventArgs e) {ExportCardPaint.Paint(e.Graphics,this,ink,true,Checked,Focused && ShowFocusCues,null);}
    protected override void OnCheckedChanged(EventArgs e) {base.OnCheckedChanged(e);Invalidate();}
    protected override void OnGotFocus(EventArgs e) {base.OnGotFocus(e);Invalidate();}
    protected override void OnLostFocus(EventArgs e) {base.OnLostFocus(e);Invalidate();}
}

public partial class Library {
    async void RepackGame() {
        var game=list.SelectedItem as Game;
        if(game==null || !game.UnityPacked || busy || launching!=0)return;
        MessageBox.Show(this,"适用于打包后加载卡顿、原始游戏文件已缺失的情况。\r\n\r\n"
            +"请先关闭游戏。接下来可选择重打包参数，新副本会另存到游戏库，当前游戏和存档会保留。",
            "Unity 重打包",MessageBoxButtons.OK,MessageBoxIcon.Information);
        try {
            using(var dialog=new SettingsDialog(storage,repack:true)) {
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                await RepackUnity(game,dialog.Result);
            }
        }
        catch(OperationCanceledException) { Append("已中断重打包，保留当前游戏。"); }
        catch(Exception ex) { Error("重打包失败："+ex.Message); }
    }
    internal async Task RepackUnity(Game game,StoragePaths options) {
        if(busy || launching!=0 || !game.UnityPacked || !InsideLibrary(game.Root) || Linked(game.exe)
            || !File.Exists(game.exe) || Game.Read(game.exe).kind!=game.kind)
            throw new IOException("请选择可用的库内 Unity 游戏。");
        running=new System.Threading.CancellationTokenSource();
        restoring=busy=true;
        try {
            ShowSelection();
            var batch=new Batch(this,running.Token,false,options);
            Append("开始重打包  "+game.Title+"  ·  "+Presets.Unity[batch.Codec]+
                (batch.UnityDiff?"  ·  图片差分":"")+(batch.WithBundles?"  ·  包含 Bundle":"  ·  保留 Bundle")+"  ·  线程 "+batch.Threads);
            await ProcessGame(game,false,false,batch);
            RefreshLibrary();
        } finally {
            running.Dispose();running=null;
            restoring=busy=false;ShowSelection();
        }
    }
    Button export;
    internal static string ExportDestination(string parent,Game game,string mode) {
        parent=Path.GetFullPath(parent);
        if(Linked(parent) || ContainsPath(GameFolder,parent) || ContainsPath(RuntimeFolder,parent) || ContainsPath(Base.TrimEnd('\\'),parent))
            throw new IOException("请选择游戏库和工具目录之外的普通文件夹。");
        string name=Path.GetFileName(game.Root)+(mode=="full"?"-还原":mode=="mtool"?"-MTool":mode=="keep"?"-独立版":mode=="dctool"?"-DCTool":"-导出");
        var path=Path.Combine(parent,name);
        for(int i=2;Directory.Exists(path) || File.Exists(path);i++)path=Path.Combine(parent,name+" ("+i+")");
        return path;
    }
    async void ExportGame() {
        var selected=SelectedGames();
        if(selected.Length==0 || busy || launching!=0)return;
        try {
            using(var dialog=new ExportDialog(selected,ink)) {
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                using(var picker=new FolderBrowserDialog {Description="选择导出位置（每个游戏新建一个目录）",ShowNewFolderButton=true}) {
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    if(selected.Length==1) {
                        var path=await ExportTo(selected[0],picker.SelectedPath,dialog.Mode,dialog.IncludeSaves);
                        if(dialog.Mode=="mtool")
                            MessageBox.Show(this,"请在 MTool 主页选择此目录中的游戏主程序（通常为 Game.exe）。\r\n"+path,"MTool 启动版已导出");
                    }
                    else {
                        int done=await ExportMany(selected,picker.SelectedPath,dialog.Mode,dialog.IncludeSaves);
                        MessageBox.Show(this,"成功导出 "+done+" / "+selected.Length+" 个游戏。"+
                            (done==selected.Length?"":"失败详情见运行日志。"),"批量导出",MessageBoxButtons.OK,
                            done==selected.Length?MessageBoxIcon.Information:MessageBoxIcon.Warning);
                    }
                }
            }
        } catch(Exception ex) { Error("导出失败："+ex.Message); }
    }
    internal async Task<int> ExportMany(Game[] selected,string parent,string mode,bool includeSaves) {
        if(busy || launching!=0)throw new IOException("正在处理游戏，请稍后再试。");
        int done=0;
        foreach(var g in selected) {
            try {
                string format=ExportDialog.NeedsRestore(g)?"full":ExportDialog.Processed(g)?mode:"copy";
                await ExportTo(g,parent,format,!ExportDialog.Rpg(g) || includeSaves);
                done++;
            } catch(Exception ex) {Append("导出失败  "+g.Title+"  "+ex.Message);}
        }
        Append("批量导出完成  "+done+" / "+selected.Length);
        return done;
    }
    internal async Task<string> ExportTo(Game game,string parent,string mode,bool includeSaves) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || Linked(game.exe) || !Paths.Equals(LibraryEntry(game.Root),game.exe))throw new IOException("请选择可用的库内游戏。");
        var now=Game.Read(game.exe);
        if(now.engine!=game.engine || now.kind!=game.kind)throw new IOException("游戏文件发生变化，请刷新后重试。");
        var dest=ExportDestination(parent,game,mode);
        restoring=busy=true;ShowSelection();
        try {
            Append("开始导出  "+game.name);
            if(game.kind=="Kiri LZ4")
                await RunPython("rpg/kirikiri.py",new {action="export",root=game.Root,exe=Path.GetFileName(game.exe),dest});
            else if(game.kind=="Unity Delta")
                await RunPython("unity.py",new {action="unity-restore",root=game.Root,exe=Path.GetFileName(game.exe),dest,library_layout=true,threads=storage.threads});
            else await RunPython("rpg/delta.py",new {action="export",root=game.Root,engine=game.engine,dest,mode,
                entry=Path.GetFileName(game.exe),include_saves=includeSaves,library=GameFolder,
                mtool_options=mode=="mtool"?new {workers=storage.deltaWorkers,direct=storage.deltaDirect,reuse=storage.deltaReuse,compensate=storage.webpCompensation}:null});
            if(!Directory.Exists(dest))throw new IOException("未找到导出的目录。");
            return dest;
        } finally {restoring=busy=false;ShowSelection();}
    }
}
