using System;
using System.Drawing;
using System.IO;
using System.Threading.Tasks;
using System.Windows.Forms;

internal sealed class ExportDialog : Form {
    readonly RadioButton full, migrate;
    readonly CheckBox saves;
    readonly bool processed, rpg, rgss;
    internal string Mode { get { return rgss ? "full" : !processed ? "copy" : full.Checked ? "full" : migrate!=null && migrate.Checked ? "dctool" : "keep"; } }
    internal bool IncludeSaves { get { return !rpg || saves.Checked; } }
    internal ExportDialog(Game game, Ink ink) {
        Text="导出游戏"; Name="ExportDialog"; StartPosition=FormStartPosition.CenterParent;
        FormBorderStyle=FormBorderStyle.FixedDialog; MinimizeBox=MaximizeBox=false;
        AutoScaleMode=AutoScaleMode.None; Font=Ink.Type(14);
        rgss=game.kind=="RGSS";
        rpg=(game.engine=="MV" || game.engine=="MZ") && game.kind!="RVF";
        processed=rpg && (game.Shared || game.ProcessedRpg || game.Has(".diffcut-nw.json"));
        int height=processed?478:rpg?258:218;
        ClientSize=new Size(590,height);
        Note(game.engine+"   /   "+game.name,20,"accent");
        if(rgss) {
            Note("还原 RGSS 资源并导出独立运行版，包含本地存档。",60,"dim");
        } else if(processed) {
            Note("以下方式均包含游戏运行库（NW.js），无需另外复制公共库。",50,"accent");
            migrate=new RadioButton { Text="DCTool 版  ·  保留裁剪，不带差分加载组件",Name="DCTool",Enabled=game.HasDelta };
            Add(migrate,26,86,530,28);
            Note(game.HasDelta?"在另一台电脑上用 DCTool 2.4.1 或更新版启动，不直接运行游戏 EXE。":"本游戏没有图片差分，不需要额外的差分加载组件。",117,"dim");
            var keep=new RadioButton { Text="独立运行版  ·  保留裁剪，自带所需加载组件",Name="Keep",Checked=true };
            Add(keep,26,152,530,28);
            Note("直接运行游戏 EXE，保留差分、WebP、音频和译表加载功能。",183,"dim");
            full=new RadioButton { Text="完全还原游戏结构",Name="Full" };
            Add(full,26,218,530,28);
            Note("展开差分和 WebP 为 PNG，移除裁剪和外挂译表加载脚本。",249,"dim");
            Note("有损画质和音质无法恢复，参数记录随导出保留。",285,"accent");
            Note("请勿将有损压缩后的游戏进行分发。",310,"accent");
        } else {
            Note("原样导出游戏文件，不进行压缩或格式转换。",60,"dim");
            if(game.Has("有损压缩参数.json"))Note("请勿将有损压缩后的游戏进行分发。",87,"accent");
        }
        if(rpg) {
            saves=new CheckBox { Text="包含本地 save 存档（个人自用时勾选）",Name="Saves" };
            Add(saves,26,height-129,536,26);
        }
        Note("请先关闭游戏。将在所选位置新建目录，不覆盖已有文件。",height-96,"dim");
        var cancel=new TileButton("取消","normal",null,()=>DialogResult=DialogResult.Cancel);
        var next=new TileButton("选择导出位置","primary",null,()=>DialogResult=DialogResult.OK);
        Add(cancel,296,height-60,104,40);Add(next,414,height-60,148,40);
        CancelButton=cancel;ink.Apply(this);Shown+=(s,e)=>ink.Apply(this);
    }
    void Add(Control c,int x,int y,int w,int h) { c.SetBounds(x,y,w,h);Controls.Add(c); }
    void Note(string value,int y,string role) {
        Add(new Label {Text=value,Tag=role,UseMnemonic=false,AutoEllipsis=true,TextAlign=ContentAlignment.MiddleLeft},24,y,546,25);
    }
}

public partial class Library {
    Button export;
    internal static string ExportDestination(string parent,Game game,string mode) {
        parent=Path.GetFullPath(parent);
        if(Linked(parent) || ContainsPath(GameFolder,parent) || ContainsPath(RuntimeFolder,parent) || ContainsPath(Base.TrimEnd('\\'),parent))
            throw new IOException("请选择游戏库和工具目录之外的普通文件夹。");
        string name=Path.GetFileName(game.Root)+(mode=="full"?"-还原":mode=="keep"?"-独立版":mode=="dctool"?"-DCTool":"-导出");
        var path=Path.Combine(parent,name);
        for(int i=2;Directory.Exists(path) || File.Exists(path);i++)path=Path.Combine(parent,name+" ("+i+")");
        return path;
    }
    async void ExportGame() {
        var game=list.SelectedItem as Game;
        if(game==null || busy || launching!=0)return;
        try {
            using(var dialog=new ExportDialog(game,ink)) {
                if(dialog.ShowDialog(this)!=DialogResult.OK)return;
                using(var picker=new FolderBrowserDialog {Description="选择导出位置（在此处新建游戏目录）",ShowNewFolderButton=true}) {
                    if(picker.ShowDialog(this)!=DialogResult.OK)return;
                    await ExportTo(game,picker.SelectedPath,dialog.Mode,dialog.IncludeSaves);
                }
            }
        } catch(Exception ex) { Error("导出失败："+ex.Message); }
    }
    internal async Task<string> ExportTo(Game game,string parent,string mode,bool includeSaves) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || Linked(game.exe))throw new IOException("请选择可用的库内游戏。");
        var now=Game.Read(game.exe);
        if(now.engine!=game.engine || now.kind!=game.kind)throw new IOException("游戏文件发生变化，请刷新后重试。");
        var dest=ExportDestination(parent,game,mode);
        restoring=busy=true;ShowSelection();
        try {
            Append("开始导出  "+game.name);
            await RunPython("rpg/delta.py",new {action="export",root=game.Root,engine=game.engine,dest,mode,
                entry=Path.GetFileName(game.exe),include_saves=includeSaves,library=GameFolder});
            if(!Directory.Exists(dest))throw new IOException("未找到导出的目录。");
            return dest;
        } finally {restoring=busy=false;ShowSelection();}
    }
}
