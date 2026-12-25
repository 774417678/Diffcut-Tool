using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed class SettingsDialog : Form {
    Ink ink;
    readonly Pick theme=new Pick("跟随系统","白天","黑夜"), level=new Pick(Presets.Rpg), unity=new Pick(Presets.Unity);
    readonly CheckBox withBundles=new CheckBox(), audioEnabled=new CheckBox(), deltaDirect=new CheckBox();
    readonly Pick audioQuality=new Pick("Q1 · 最小体积","Q2 · 空间优先","Q3 · 紧凑","Q4 · 节省空间","Q5 · 均衡","Q6 · 高音质","Q7 · 高保真（推荐）","Q8 · 更高保真","Q9 · 最高保真");
    readonly Pick deltaWorkers=new Pick("0 · 关闭并行","1","2 · 推荐","3","4");
    readonly Pick webp=new Pick("关闭 · 仅差分","无损 WebP","有损 WebP");
    readonly NumericUpDown method=new NumericUpDown(), webQuality=new NumericUpDown();
    readonly NumericUpDown workers=new NumericUpDown(), threads=new NumericUpDown(), quality=new NumericUpDown();
    readonly CheckBox updates=new CheckBox(), twice=new CheckBox(), shared=new CheckBox();
    readonly TextBox path=new TextBox(), defaultPath=new TextBox();
    readonly TileButton[] tabs=new TileButton[5];
    readonly Timer watch=new Timer { Interval=1500 };
    readonly string[] modes={"system","light","dark"};
    readonly string[] names={"启动器","RPG Maker","Unity","RPG 音频","性能"};
    readonly string[] tips={"界面与游戏库","RPG Maker  ·  图片差分","UnityFS  ·  容器与纹理","MV / MZ  ·  音频压缩","运行性能"};
    readonly Font heading=Ink.Type(21,true), small=Ink.Type(13);
    TileButton browse, resetPath, compression;
    bool compressionExpanded;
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
        available = latest!=null && latest>UpdateCheck.Current ? latest : null;
        release.Text=available==null?"打开发布页":"安装更新";
        release.Visible=latest==null || available!=null;
        Invalidate();
    }
    Version available;
    internal Version RequestedUpgrade;
    void OpenRelease() {
        if (available!=null) {
            if (locked) { MessageBox.Show(this,"请等待当前操作结束。"); return; }
            if (MessageBox.Show(this,"返回主窗口选择更新包？未保存的设置将被放弃。",Text,MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
            RequestedUpgrade=available; DialogResult=DialogResult.Cancel; return;
        }
        try { System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(UpdateCheck.ReleasePage){UseShellExecute=true}); }
        catch(Exception ex) {MessageBox.Show(this,ex.Message+"\r\n"+UpdateCheck.ReleasePage,Text);}
    }
    internal SettingsDialog(StoragePaths input,bool lockPath=false) {
        locked=lockPath;savedPath=DisplayPath(input);
        Text="设置  ·  Diffcut Tool"; AutoScaleMode=AutoScaleMode.None; Font=Ink.Type(14);
        FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=MaximizeBox=ShowInTaskbar=false;
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(734,482); DoubleBuffered=true;
        tabs[0]=ButtonAt(names[0],"quiet",22,80,142,()=>SelectPage(0));
        compression=ButtonAt("压缩参数","quiet",22,120,142,ToggleCompression);
        compression.Glyph="right";
        compression.AccessibleDescription="展开压缩参数二级选项";
        for(int i=1;i<=3;i++) {
            int n=i; tabs[i]=ButtonAt(names[i],"quiet",44,160+(i-1)*32,120,()=>SelectPage(n));
            tabs[i].Height=31;
            tabs[i].Visible=false;
        }
        tabs[4]=ButtonAt(names[4],"quiet",22,160,142,()=>SelectPage(4));
        checkUpdate=ButtonAt("检查更新","active",22,329,142,CheckNow);
        release=ButtonAt("打开发布页","quiet",22,371,142,OpenRelease);
        release.Visible=false;
        foreach(var tab in tabs)tab.LeftAligned=true;
        compression.LeftAligned=checkUpdate.LeftAligned=release.LeftAligned=true;
        FormClosed+=(s,e)=>checking.Cancel();
        Place(theme,462,96,216);
        Check(updates,"启动时在后台检测新版本",158);Check(twice,"双击游戏头像或名称启动游戏",190);twice.Width=326;
        defaultPath.Name="DefaultGameLibrary";defaultPath.ReadOnly=true;defaultPath.BorderStyle=BorderStyle.None;defaultPath.Tag="input";
        defaultPath.Text=new StoragePaths().Games;Place(defaultPath,228,263,314);
        resetPath=ButtonAt("恢复默认路径","normal",552,253,126,()=>path.Text=defaultPath.Text);
        resetPath.OnPaper=true;
        path.Name="GameLibraryPath";path.BorderStyle=BorderStyle.None;path.Tag="input";Place(path,228,335,340);
        browse=ButtonAt("浏览…","normal",586,325,92,delegate {
            using(var picker=new FolderBrowserDialog {Description="选择游戏库目录",ShowNewFolderButton=true}) {
                try {
                    string current=new StoragePaths {game=path.Text}.Games;
                    if(Directory.Exists(current))picker.SelectedPath=current;
                } catch(ArgumentException) {} catch(IOException) {} catch(NotSupportedException) {}
                if(picker.ShowDialog(this)==DialogResult.OK)path.Text=picker.SelectedPath;
            }
        });
        browse.OnPaper=true;
        path.ReadOnly=locked;browse.Enabled=resetPath.Enabled=!locked;
        permissions=ButtonAt("目录权限…","normal",552,190,126,delegate {DirectoryLabels.Show(this);});
        permissions.OnPaper=true;permissions.Enabled=!locked;
        Place(level,462,82,216); Number(workers,128,16);
        Place(webp,462,174,216);Number(method,220,6);Number(webQuality,266,100);
        webp.Name="WebP";method.Name="WebPMethod";webQuality.Name="WebPQuality";
        method.Minimum=webQuality.Minimum=0;
        webp.Changed=()=>{method.Enabled=webQuality.Enabled=webp.SelectedIndex!=0;Invalidate();};
        Check(shared,"从游戏提取并共享 NW.js（测试）",351);
        Check(audioEnabled,"压缩 Ogg Vorbis 音频（有损）",82);
        audioEnabled.Name="AudioEnabled";audioQuality.Name="AudioQuality";
        Place(audioQuality,422,131,256);
        audioEnabled.CheckedChanged+=(s,e)=>{audioQuality.Enabled=audioEnabled.Checked;Invalidate();};
        audioQuality.Changed=()=>Invalidate();
        Place(unity,420,84,258);Number(quality,161,255);Number(threads,211,16);
        Check(withBundles,"一并打包 Bundle",287);withBundles.Name="WithBundles";withBundles.Width=190;
        unity.Changed=()=>{quality.Enabled=threads.Enabled=unity.SelectedIndex>=2;Invalidate();};
        deltaWorkers.Name="DeltaWorkers";Place(deltaWorkers,462,84,216);
        Check(deltaDirect,"RGBA 直传（实验性，仅 MV）",221);deltaDirect.Name="DeltaDirect";
        theme.Changed=()=>Apply(true);
        ButtonAt("重置此页","quiet",20,421,135,()=>LoadPage(new StoragePaths(),page));
        CancelButton=ButtonAt("取消","normal",478,421,99,()=>DialogResult=DialogResult.Cancel);
        AcceptButton=ButtonAt("保存设置","primary",588,421,124,SaveSettings);
        for(int i=0;i<tabs.Length;i++)LoadPage(input,i);
        SelectPage(0);Shown+=(s,e)=>{Apply(true);watch.Start();};
        watch.Tick+=(s,e)=>Apply(false);
    }
    void Apply(bool force) {
        bool dark=Ink.Dark(modes[theme.SelectedIndex]);
        if(!force && ink!=null && ink.Night==dark)return;
        ink=new Ink(dark);ink.Apply(this);
    }
    static string DisplayPath(StoragePaths input) {
        try {return input.Games;}
        catch(ArgumentException) {return input.game;}
        catch(IOException) {return input.game;}
        catch(NotSupportedException) {return input.game;}
    }
    void LoadPage(StoragePaths input,int n) {
        if(n==0){theme.SelectedIndex=Array.IndexOf(modes,input.theme);updates.Checked=input.updates;twice.Checked=input.doubleClick;path.Text=locked?savedPath:DisplayPath(input);}
        if(n==1){level.SelectedIndex=Array.IndexOf(Presets.Levels,input.level);workers.Value=input.workers;shared.Checked=input.share;
            webp.SelectedIndex=input.webp;method.Value=input.webpMethod;webQuality.Value=input.webpQuality;}
        if(n==4){deltaWorkers.SelectedIndex=StoragePaths.ValidDeltaWorkers(input.deltaWorkers);deltaDirect.Checked=input.deltaDirect;}
        if(n==3){audioEnabled.Checked=input.audioEnabled;audioQuality.SelectedIndex=input.audioQuality-1;audioQuality.Enabled=audioEnabled.Checked;}
        if(n==2){withBundles.Checked=input.withBundles;unity.SelectedIndex=input.unity;quality.Value=input.quality;threads.Value=input.threads;}
    }
    void SaveSettings() {
        try {
            var next=new StoragePaths {game=path.Text,theme=modes[theme.SelectedIndex],updates=updates.Checked,doubleClick=twice.Checked,
                share=shared.Checked,rgssDelta=false,level=Presets.Levels[level.SelectedIndex],workers=(int)workers.Value,deltaWorkers=deltaWorkers.SelectedIndex,deltaDirect=deltaDirect.Checked,
                webp=webp.SelectedIndex,webpMethod=(int)method.Value,webpQuality=(int)webQuality.Value,
                audioEnabled=audioEnabled.Checked,audioQuality=audioQuality.SelectedIndex+1,
                unity=unity.SelectedIndex,withBundles=withBundles.Checked,quality=(int)quality.Value,threads=(int)threads.Value};
            next.Save();Result=next;DialogResult=DialogResult.OK;
        } catch(Exception ex){SelectPage(0);MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    void ToggleCompression() {
        compressionExpanded=!compressionExpanded;
        for(int i=1;i<=3;i++)tabs[i].Visible=compressionExpanded;
        tabs[4].Top=compressionExpanded?256:160;
        compression.Glyph=compressionExpanded?"down":"right";
        compression.AccessibleDescription=compressionExpanded?"收起压缩参数二级选项":"展开压缩参数二级选项";
        if(!compressionExpanded && page>=1 && page<=3)SelectPage(0);
        else compression.Invalidate();
    }
    void SelectPage(int n) {
        page=n;
        compression.StyleKey=n>=1 && n<=3?"active":"quiet";
        compression.Invalidate();
        for(int i=0;i<tabs.Length;i++){tabs[i].StyleKey=n==i?"active":"quiet";tabs[i].Invalidate();}
        permissions.Visible=theme.Visible=updates.Visible=twice.Visible=path.Visible=browse.Visible=defaultPath.Visible=resetPath.Visible=n==0;
        level.Visible=workers.Visible=shared.Visible=webp.Visible=method.Visible=webQuality.Visible=n==1;
        withBundles.Visible=unity.Visible=quality.Visible=threads.Visible=n==2;
        audioEnabled.Visible=audioQuality.Visible=n==3;
        deltaWorkers.Visible=deltaDirect.Visible=n==4;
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
        Ink.Write(g,updateStatus,small,new Rectangle(36,300,138,27),ink.Muted);
        Ink.Write(g,tips[page],heading,new Rectangle(217,40,460,36),ink.Text);
        Action<string,int> label=(s,y)=>Ink.Write(g,s,Font,new Rectangle(218,y,200,40),ink.Text);
        Action<string,int> note=(s,y)=>Ink.Write(g,s,small,new Rectangle(218,y,465,24),ink.Muted);
        if(page==0) {
            label("外观主题",96);
            note("默认游戏库（启动器旁的 game 文件夹）",229);
            Ink.Fill(g,ink.Field,new Rectangle(216,254,328,37),9);
            note("当前游戏库路径（可输入或浏览）",301);
            Ink.Fill(g,ink.Field,new Rectangle(216,326,362,37),9);
            note(locked?"处理或启动期间暂不能切换目录。":"相对路径以启动器目录为准；保存后切换，不移动已有游戏。",370);
        } else if(page==1) {
            label("无损差分等级 · zlib",82);label("图片处理线程数  ·  1–16",128);
            label("独立图片 · WebP",174);label("WebP 压缩级别  ·  0–6",220);
            label("WebP 压缩质量  ·  0–100",266);
            foreach(int y in new[]{128,220,266})Ink.Fill(g,ink.Field,new Rectangle(551,y,127,37),9);
            note(webp.SelectedIndex==0?"关闭时只做图片差分。启用后仅替换体积变小的独立图片。":
                 webp.SelectedIndex==1?"无损时质量控制压缩力度，不降低画质。逐像素校验。":
                 "有损仅处理图片、背景和标题等目录。质量越高，细节越多。",306);
            note("级别越高通常越慢。差分图及其基准图不转码。",328);
        } else if(page==4) {
            label("差分图片加载线程数",84);
            note("仅影响从工具启动的 MV / MZ 差分游戏。",137);
            note("0 关闭并行；2 推荐。线程越多，内存占用可能越高。",161);
            note("下次启动游戏时生效；旧版加载器可能不支持。",185);
            note("尝试把差分像素直接交给游戏，省去 PNG 重编码和再解码。",264);
            note("默认关闭。可能增加内存；若画面异常，关闭后重启游戏。",288);
        } else if(page==3) {
            label("音质 · 可变码率",131);
            int q=audioQuality.SelectedIndex+1;
            note(audioEnabled.Checked?(q<=3?"空间优先：也会重编码中等码率音乐，可能听出音质下降。":"Q 值越高，通常保留的细节越多，体积也越大。") : "关闭后原样复制音频，不改变音质或文件格式。",181);
            note(audioEnabled.Checked && q<=3?"仅无循环标记时，允许补齐最多 2 毫秒的尾部静音。":"推荐 Q7。偏向保真，但不等于无损。",205);
            label("自动保护",233);
            note("保留声道、采样率和循环标记，跳过低码率与短音效。",272);
            note("只有复核通过且至少缩小 5% 才替换副本中的音频。",296);
            note("需 FFmpeg（libvorbis），未找到时保留原音频。",336);
            note("从 tools/ffmpeg 或系统 PATH 读取，不随包分发。",359);
        } else {
            label("默认压缩方案",84);
            note("LZ4HC 读取快；LZMA 更侧重压缩率。",126);
            label("Crunch 质量  ·  1–255",161);label("Crunch 线程数  ·  1–16",211);
            foreach(int y in new[]{161,211})Ink.Fill(g,ink.Field,new Rectangle(551,y,127,37),9);
            note("Crunch 仅用于松散资源，会有损重编码纹理。",253);
            Ink.Write(g,"如遇 CG 图像加载失败，请关闭后尝试",small,new Rectangle(418,287,270,39),ink.Muted);
            note("同时无损重压缩已有 UnityFS 主容器和外部 Bundle。",326);
            note("跟随 LZ4HC / LZMA，不做 Crunch；无法校验的 Bundle 原样保留。",351);
        }
    }
}
