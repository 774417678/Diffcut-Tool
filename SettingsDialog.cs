using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class SettingsDialog : Form {
    Ink ink;
    readonly Pick theme=new Pick("跟随系统","白天","黑夜"), level=new Pick(Presets.Rpg), unity=new Pick(Presets.Unity);
    readonly NumericUpDown workers=new NumericUpDown(), threads=new NumericUpDown(), quality=new NumericUpDown();
    readonly CheckBox updates=new CheckBox(), twice=new CheckBox(), shared=new CheckBox();
    readonly TextBox path=new TextBox();
    readonly TileButton[] tabs=new TileButton[3];
    readonly Timer watch=new Timer { Interval=1500 };
    readonly string[] modes={"system","light","dark"};
    readonly string[] names={"启动器","RPG Maker","Unity"};
    readonly string[] tips={"界面与游戏库","MV / MZ  ·  无损图片差分","UnityFS  ·  容器与纹理"};
    readonly Font heading=Ink.Type(21,true), small=Ink.Type(13);
    TileButton browse;
    int page;
    internal StoragePaths Result { get; private set; }
    readonly bool locked;
    readonly string savedPath;
    TileButton permissions, checkUpdate, release;
    readonly System.Threading.CancellationTokenSource checking=new System.Threading.CancellationTokenSource();
    string updateStatus="当前版本 v"+UpdateCheck.Current;
    internal System.Net.Http.HttpMessageHandler UpdateHandler { get; set; }
    async void CheckNow() {
        if(!checkUpdate.Enabled)return;
        var token=checking.Token;
        checkUpdate.Enabled=false;checkUpdate.Text="检查中…";
        release.Visible=false;updateStatus="正在查询 GitHub…";Invalidate();
        var latest=await System.Threading.Tasks.Task.Run(()=>UpdateCheck.LatestAsync(token,UpdateHandler));
        if(token.IsCancellationRequested || IsDisposed || Disposing)return;
        checkUpdate.Enabled=true;checkUpdate.Text="检查更新";
        updateStatus=latest==null?"检查失败，请重试":latest>UpdateCheck.Current?"发现新版 v"+latest:
            latest==UpdateCheck.Current?"已是最新版 v"+latest:"本地高于 v"+latest;
        release.Visible=latest==null || latest>UpdateCheck.Current;
        Invalidate();
    }
    void OpenRelease() {
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateCheck.ReleasePage){UseShellExecute=true}); }
        catch(Exception ex) {MessageBox.Show(this,ex.Message+"\r\n"+UpdateCheck.ReleasePage,Text);}
    }
    internal SettingsDialog(StoragePaths input,bool lockPath=false) {
        locked=lockPath;savedPath=input.game;
        Text="设置  ·  Diffcut Tool"; AutoScaleMode=AutoScaleMode.None; Font=Ink.Type(14);
        FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=MaximizeBox=ShowInTaskbar=false;
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(734,482); DoubleBuffered=true;
        for(int i=0;i<tabs.Length;i++) {
            int n=i; tabs[i]=ButtonAt(names[i],"quiet",22,88+i*48,142,()=>SelectPage(n));
        }
        checkUpdate=ButtonAt("检查更新","active",24,313,138,CheckNow);
        release=ButtonAt("打开发布页","quiet",24,355,138,OpenRelease);
        release.Visible=false;
        FormClosed+=(s,e)=>checking.Cancel();
        Place(theme,462,96,216);
        Check(updates,"启动时在后台检测新版本",158);Check(twice,"双击游戏头像或名称启动游戏",202);
        path.BorderStyle=BorderStyle.None;path.Tag="input";Place(path,228,304,340);
        browse=ButtonAt("浏览…","normal",586,294,92,delegate {
            using(var picker=new FolderBrowserDialog {Description="选择游戏库目录",ShowNewFolderButton=true}) {
                if (Path.IsPathRooted(path.Text) && Directory.Exists(path.Text))picker.SelectedPath=path.Text;
                if(picker.ShowDialog(this)==DialogResult.OK)path.Text=picker.SelectedPath;
            }
        });
        browse.OnPaper=true;
        path.ReadOnly=locked;browse.Enabled=!locked;
        permissions=ButtonAt("目录权限…","normal",552,244,126,delegate {DirectoryLabels.Show(this);});
        permissions.OnPaper=true;permissions.Enabled=!locked;
        Place(level,462,96,216); Number(workers,174,16); Check(shared,"从游戏提取并共享 NW.js（测试）",251);
        Place(unity,420,96,258);Number(quality,183,255); Number(threads,245,16);
        unity.Changed=()=>{quality.Enabled=threads.Enabled=unity.SelectedIndex>=2;Invalidate();};
        theme.Changed=()=>Apply(true);
        ButtonAt("重置此页","quiet",20,421,135,()=>LoadPage(new StoragePaths(),page));
        CancelButton=ButtonAt("取消","normal",478,421,99,()=>DialogResult=DialogResult.Cancel);
        AcceptButton=ButtonAt("保存设置","primary",588,421,124,SaveSettings);
        for(int i=0;i<3;i++)LoadPage(input,i);
        SelectPage(0);Shown+=(s,e)=>{Apply(true);watch.Start();};
        watch.Tick+=(s,e)=>Apply(false);
    }
    void Apply(bool force) {
        bool dark=Ink.Dark(modes[theme.SelectedIndex]);
        if(!force && ink!=null && ink.Night==dark)return;
        ink=new Ink(dark);ink.Apply(this);
    }
    void LoadPage(StoragePaths input,int n) {
        if(n==0){theme.SelectedIndex=Array.IndexOf(modes,input.theme);updates.Checked=input.updates;twice.Checked=input.doubleClick;path.Text=locked?savedPath:input.game;}
        if(n==1){level.SelectedIndex=Array.IndexOf(Presets.Levels,input.level);workers.Value=input.workers;shared.Checked=input.share;}
        if(n==2){unity.SelectedIndex=input.unity;quality.Value=input.quality;threads.Value=input.threads;}
    }
    void SaveSettings() {
        try {
            var next=new StoragePaths {game=path.Text,theme=modes[theme.SelectedIndex],updates=updates.Checked,doubleClick=twice.Checked,
                share=shared.Checked,level=Presets.Levels[level.SelectedIndex],workers=(int)workers.Value,
                unity=unity.SelectedIndex,quality=(int)quality.Value,threads=(int)threads.Value};
            next.Save();Result=next;DialogResult=DialogResult.OK;
        } catch(Exception ex){SelectPage(0);MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    void SelectPage(int n) {
        page=n;
        for(int i=0;i<3;i++){tabs[i].StyleKey=n==i?"active":"quiet";tabs[i].Invalidate();}
        permissions.Visible=theme.Visible=updates.Visible=twice.Visible=path.Visible=browse.Visible=n==0;
        level.Visible=workers.Visible=shared.Visible=n==1;
        unity.Visible=quality.Visible=threads.Visible=n==2;
        Invalidate();
    }
    void Place(Control c,int x,int y,int w) {
        c.SetBounds(x,y,w,39);Controls.Add(c);
    }
    TileButton ButtonAt(string label,string style,int x,int y,int w,Action run) {
        var b=new TileButton(label,style,null,run);Place(b,x,y,w);return b;
    }
    void Number(NumericUpDown c,int y,int max) {
        c.Minimum=1;c.Maximum=max;c.BorderStyle=BorderStyle.None;c.Tag="input";Place(c,563,y+9,103);
    }
    void Check(CheckBox c,string label,int y) {
        c.BackColor=Color.Transparent;c.Text=label;c.Cursor=Cursors.Hand;Place(c,218,y,459);
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {if(!checking.IsCancellationRequested)checking.Cancel();checking.Dispose();watch.Dispose();heading.Dispose();small.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        base.OnPaintBackground(e);if(ink==null)return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        Ink.Fill(g,ink.Paper,new Rectangle(182,22,530,379),18,ink.Line);
        Ink.Write(g,"设置",heading,new Rectangle(37,32,130,33),ink.Text);
        Ink.Star(g,103,49,8,ink.Gold);
        Ink.Write(g,updateStatus,small,new Rectangle(9,278,164,28),ink.Muted,true);
        Ink.Write(g,tips[page],heading,new Rectangle(217,40,460,36),ink.Text);
        Action<string,int> label=(s,y)=>Ink.Write(g,s,Font,new Rectangle(218,y,200,40),ink.Text);
        Action<string,int> note=(s,y)=>Ink.Write(g,s,small,new Rectangle(218,y,465,24),ink.Muted);
        if(page==0) {
            label("外观主题",96);
            Ink.Write(g,"游戏库位置",Font,new Rectangle(218,241,210,42),ink.Text);
            Ink.Fill(g,ink.Field,new Rectangle(216,295,362,37),9);
            note(locked?"处理或启动期间暂不能切换目录。压缩参数从下一批起生效。":"相对路径以启动器目录为准。切换位置不会移动已有游戏。",345);
        } else if(page==1) {
            label("差分压缩等级",96);label("图片处理线程数  ·  1–16",174);
            Ink.Fill(g,ink.Field,new Rectangle(551,174,127,37),9);
            note("等级越高通常耗时越长，所有等级均逐像素无损校验。",137);
            note("并行数越高，占用的内存越多。",213);
            note("仅复用本地游戏自带的运行库，不联网下载。",294);
            note("如需让副本保留自己的运行库，请取消勾选。",319);
            note("游戏库中选中 MV/MZ 游戏，点「加载翻译」导入本地 JSON。",352);
        } else {
            label("默认压缩方案",96);
            note("LZ4HC 读取快；LZMA 更侧重压缩率。",138);
            label("Crunch 质量  ·  1–255",183);label("Crunch 线程数  ·  1–16",245);
            foreach(int y in new[]{183,245})Ink.Fill(g,ink.Field,new Rectangle(551,y,127,37),9);
            note("仅选择 Crunch 时使用这两项参数，质量越高保留的细节越多。",302);
            note("Crunch 会有损重编码纹理，正式处理前会再次确认。",330);
        }
    }
}
