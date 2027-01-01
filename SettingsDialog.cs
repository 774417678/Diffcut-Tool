using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed partial class SettingsDialog : Form, IMessageFilter {
    Ink ink;
    readonly Pick ntfs=new Pick("开启","自动","关闭") {Name="NtfsCompression"};
    static readonly string[] ntfsModes={"on","auto","off"};
    readonly Pick theme=new Pick("跟随系统","白天","黑夜"), level=new Pick(Presets.Rpg), unity=new Pick("LZ4HC","LZMA");
    readonly Pick unityImage=new Pick("保留原纹理","Crunch（有损）"), kiriFormat=new Pick("LZ4","LZ4 HC");
    // Index bits preserve the two independent CTEX filters of existing profiles.
    readonly Pick godotImageFormat=new Pick("保留原图","无损 WebP","有损 WebP","按原图分流（无损 / 有损）");
    readonly NumericUpDown godotLossyQuality=new NumericUpDown();
    readonly CheckBox rpgDiffcut=new CheckBox(), godotDiffcut=new CheckBox();
    readonly CheckBox unityDiff=new CheckBox(), withBundles=new CheckBox(), audioEnabled=new CheckBox(), deltaDirect=new CheckBox(), deltaReuse=new CheckBox();
    readonly CheckBox videoEnabled=new CheckBox();
    readonly Pick videoCodec=new Pick("AV1","H.265");
    readonly Pick audioCodec=new Pick("Vorbis","Opus"), opusRate=new Pick("128 / 64 kbps","160 / 80 kbps","192 / 96 kbps","256 / 128 kbps");
    readonly Pick hevcPreset=new Pick(StoragePaths.HevcPresets);
    readonly NumericUpDown av1Preset=new NumericUpDown(), av1Crf=new NumericUpDown(), hevcCrf=new NumericUpDown();
    readonly Pick godotVideo=new Pick("Theora · 帧间","AV1 · DCTool 扩展");
    string GodotVideoMode { get { return StoragePaths.GodotVideos[godotVideo.SelectedIndex+1]; } }
    readonly NumericUpDown godotWorkers=new NumericUpDown(), godotTheoraQuality=new NumericUpDown(), godotAv1Preset=new NumericUpDown(), godotAv1Crf=new NumericUpDown();
    readonly NumericUpDown godotWebpMethod=new NumericUpDown(), godotWebpQuality=new NumericUpDown();
    readonly CheckBox optRuntime=new CheckBox();
    readonly CheckBox optExtraMP3=new CheckBox(),optLzx=new CheckBox(),optSkipProject=new CheckBox(),optDelta=new CheckBox();
    readonly CheckBox godotAudioEnabled=new CheckBox(), godotVideoEnabled=new CheckBox();
    readonly CheckBox customRate=new CheckBox(), customPreset=new CheckBox(), customCrf=new CheckBox(), customQuality=new CheckBox();
    readonly NumericUpDown godotRate=new NumericUpDown(),kiriWorkers=new NumericUpDown(),kiriLevel=new NumericUpDown();
    readonly CheckBox kiriAudioEnabled=new CheckBox(), kiriVideoEnabled=new CheckBox();
    readonly CheckBox kiriDelta=new CheckBox(), kiriPimg=new CheckBox();
    readonly int[] children={1,2,3,7,8,9,4};
    readonly Pick audioQuality=new Pick("Q1 · 最小体积","Q2 · 空间优先","Q3 · 紧凑","Q4 · 节省空间","Q5 · 均衡","Q6 · 高音质","Q7 · 高保真（推荐）","Q8 · 更高保真","Q9 · 最高保真");
    readonly Pick deltaWorkers=new Pick("0 · 关闭并行","1","2 · 推荐","3","4");
    readonly Pick deltaMode=new Pick("兼容 · XOR","掩码 · 快速","掩码 · 体积优先");
    readonly Pick imageFormat=new Pick("无损 PNG","有损 PNG","无损 WebP","有损 WebP","自动选择");
    readonly CheckBox imageReencode=new CheckBox(), webpCompensation=new CheckBox();
    readonly NumericUpDown method=new NumericUpDown(), webQuality=new NumericUpDown();
    readonly NumericUpDown workers=new NumericUpDown(), threads=new NumericUpDown(), quality=new NumericUpDown();
    readonly CheckBox updates=new CheckBox(), twice=new CheckBox(), shared=new CheckBox();
    readonly TextBox runtimePath=new TextBox(), path=new TextBox(), defaultPath=new TextBox();
    readonly TileButton[] tabs=new TileButton[12];
    readonly CheckBox lanLogin=new CheckBox{Name="LanLogin"};
    bool originalLogin;
    readonly Timer watch=new Timer { Interval=1500 };
    readonly string[] modes={"system","light","dark"};
    readonly string[] names={"启动器","RPG Maker","Unity","Godot","其他","性能","agent","Kirikiri","音频压缩","视频压缩","局域网","预设"};
    readonly string[] tips={"界面与游戏库","RPG Maker  ·  压缩参数","Unity  ·  压缩参数","Godot  ·  压缩参数","其他  ·  磁盘压缩","运行性能","agent  ·  游戏库助手","Kirikiri  ·  压缩参数","音频压缩","视频压缩","局域网","预设"};
    readonly Font heading=Ink.Type(21,true), small=Ink.Type(13);
    TileButton browseRuntime,resetRuntime,browse, resetPath, compression;
    bool compressionExpanded;
    int page;
    internal StoragePaths Result { get; private set; }
    readonly bool locked, repack;
    readonly string savedPath,savedRuntime;
    TileButton permissions, checkUpdate, release;
    readonly System.Threading.CancellationTokenSource checking=new System.Threading.CancellationTokenSource();
    string updateStatus="当前版本 v"+UpdateCheck.Display;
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
    internal SettingsDialog(StoragePaths input,bool lockPath=false,bool repack=false,CompressionProfile editing=null) {
        editingProfile=editing;
        this.repack=repack;
        locked=lockPath;savedPath=DisplayPath(input);savedRuntime=DisplayPath(input,true);
        Text="设置  ·  Diffcut Tool"; AutoScaleMode=AutoScaleMode.None; Font=Ink.Type(14);
        FormBorderStyle=FormBorderStyle.FixedDialog;MinimizeBox=MaximizeBox=ShowInTaskbar=false;
        StartPosition=FormStartPosition.CenterParent;ClientSize=new Size(734,repack?482:558); DoubleBuffered=true;
        tabs[6]=ButtonAt("agent","quiet",22,82,142,()=>SelectPage(6));
        Check(agent,"启用右侧悬浮头像",94);
        tabs[0]=ButtonAt(names[0],"quiet",22,49,142,()=>SelectPage(0));
        tabs[10]=ButtonAt(names[10],"quiet",22,115,142,()=>SelectPage(10));
        Check(lanLogin,"局域网请求开机自启",92);
        tabs[11]=ButtonAt("预设","quiet",22,148,142,()=>SelectPage(11));
        compression=ButtonAt("压缩参数","quiet",22,181,142,ToggleCompression);
        compression.Glyph="right";
        compression.AccessibleDescription="展开压缩参数二级选项";
        for(int i=0;i<children.Length;i++) {
            int n=children[i];
            tabs[n]=ButtonAt(names[n],"quiet",40,214+i*21,124,()=>SelectPage(n));
            tabs[n].Height=21;
            tabs[n].Visible=false;
        }
        tabs[5]=ButtonAt(names[5],"quiet",22,214,142,()=>SelectPage(5));
        checkUpdate=ButtonAt("检查更新","active",22,418,142,CheckNow);
        release=ButtonAt("打开发布页","quiet",22,456,142,OpenRelease);
        release.Visible=false;
        foreach(var tab in tabs){tab.LeftAligned=true;if(tab.Left==22)tab.Height=33;}compression.Height=33;
        compression.LeftAligned=checkUpdate.LeftAligned=release.LeftAligned=true;
        FormClosed+=(s,e)=>checking.Cancel();
        Place(theme,462,96,216);
        Check(updates,"启动时检查新版和公告，有新内容时弹窗",158);Check(twice,"双击游戏头像或名称启动游戏",190);twice.Width=326;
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
        runtimePath.Name="RuntimeLibraryPath";runtimePath.BorderStyle=BorderStyle.None;runtimePath.Tag="input";
        Place(runtimePath,228,407,236);
        resetRuntime=ButtonAt("恢复默认","normal",484,397,94,()=>runtimePath.Text=new StoragePaths().Runtimes);
        browseRuntime=ButtonAt("浏览…","normal",586,397,92,delegate {
            using(var picker=new FolderBrowserDialog {Description="选择公共 NW.js 运行库目录",ShowNewFolderButton=true}) {
                if(Directory.Exists(runtimePath.Text))picker.SelectedPath=runtimePath.Text;
                if(picker.ShowDialog(this)==DialogResult.OK)runtimePath.Text=picker.SelectedPath;
            }
        });
        resetRuntime.OnPaper=browseRuntime.OnPaper=true;
        runtimePath.ReadOnly=locked;resetRuntime.Enabled=browseRuntime.Enabled=!locked;
        path.ReadOnly=locked;browse.Enabled=resetPath.Enabled=!locked;
        permissions=ButtonAt("目录权限…","normal",552,190,126,delegate {DirectoryLabels.Show(this);});
        permissions.OnPaper=true;permissions.Enabled=!locked;
        DiffcutSwitch(rpgDiffcut,"RpgDiffcut","RPG Maker 图片差分与图集（含 RGSS 外置 PNG）");
        DiffcutSwitch(godotDiffcut,"GodotDiffcut","Godot PCK 相同资源去重");
        DiffcutSwitch(kiriDelta,"KiriDelta","Kirikiri 图片差分与重复数据合并");
        DiffcutSwitch(unityDiff,"UnityDiff","Unity 图片差分（实验性）");
        BuildCompressionPages();
        Presets.UnityWarnings(this,unity,unityDiff);
        unity.Changed=unityImage.Changed=UpdateUnity;
        unityDiff.CheckedChanged+=(s,e)=>UpdateUnity();
        imageFormat.Changed=UpdateImageOptions;
        rpgDiffcut.CheckedChanged+=(s,e)=>UpdateImageOptions();
        godotDiffcut.CheckedChanged+=RefreshMedia;kiriDelta.CheckedChanged+=RefreshMedia;
        godotImageFormat.Changed=kiriFormat.Changed=audioCodec.Changed=videoCodec.Changed=godotVideo.Changed=UpdateMedia;
        deltaWorkers.Name="DeltaWorkers";Place(deltaWorkers,462,84,216);
        Check(deltaReuse,"重复图像复用",168);deltaReuse.Name="DeltaReuse";
        deltaReuse.AccessibleDescription="极大优化性能，图像加载出错时可尝试关闭";
        Check(deltaDirect,"RGBA 直传（实验性，仅 MV）",249);deltaDirect.Name="DeltaDirect";
        Check(webpCompensation,"WebP 补偿",338);webpCompensation.Name="WebPCompensation";
        webpCompensation.AccessibleDescription="针对 NW.js 原生算法对不同图像格式的处理差异（通常肉眼看不出区别），对 WebP 进行像素级还原补偿。仅对 WebP 生效，会造成额外性能开销。";
        theme.Changed=()=>Apply(true);
        int footer=ClientSize.Height-61;
        ButtonAt("重置此页","quiet",20,footer,135,ResetPage);
        CancelButton=ButtonAt("取消","normal",478,footer,99,()=>DialogResult=DialogResult.Cancel);
        AcceptButton=ButtonAt(repack?"开始重打包":"保存设置","primary",588,footer,124,SaveSettings);
        input=input.Draft();input.Normalize();
        if(!repack && editing==null)BuildProfiles(input);
        for(int i=0;i<tabs.Length;i++)LoadPage(input,i);
        if(!repack && editing==null)originalLogin=lanLogin.Checked=LanHost.AutoStart;
        SelectPage(repack?2:0);
        if(editing!=null)SetupProfileEditor(editing);
        if(repack) {
            Text="Unity 重打包参数";
            foreach(var tab in tabs)tab.Visible=false;
            compression.Visible=checkUpdate.Visible=false;
            ClientSize=new Size(574,482);
            foreach(Control c in Controls)if(c.Left>=182)c.Left-=160;
        }
        Shown+=(s,e)=>{
            Apply(true);watch.Start();
            if(!wheelRegistered){Application.AddMessageFilter(this);wheelRegistered=true;}
        };
        watch.Tick+=(s,e)=>Apply(false);
    }
    void Apply(bool force) {
        bool dark=Ink.Dark(modes[theme.SelectedIndex]);
        if(!force && ink!=null && ink.Night==dark)return;
        ink=new Ink(dark);ink.Apply(this);ThemeCompression();ThemeProfiles();
    }
    static string DisplayPath(StoragePaths input,bool runtime=false) {
        try {return runtime?input.Runtimes:input.Games;}
        catch(ArgumentException) {return runtime?input.runtime:input.game;}
        catch(IOException) {return runtime?input.runtime:input.game;}
        catch(NotSupportedException) {return runtime?input.runtime:input.game;}
    }
    void UpdateImageOptions() {
        method.Enabled=imageFormat.SelectedIndex>=2;
        webQuality.Enabled=imageFormat.SelectedIndex!=0;
        webQuality.AccessibleName=(imageFormat.SelectedIndex==2 || imageFormat.SelectedIndex==4?"无损编码力度":"有损图像质量")+"  ·  0–100";
        level.Enabled=rpgDiffcut.Checked;deltaMode.Enabled=rpgDiffcut.Checked && imageReencode.Checked;pages[1].RefreshRows();
        Invalidate();
    }
    void UpdateUnity() {
        unityImage.Enabled=!unityDiff.Checked;
        if(unityDiff.Checked && unityImage.SelectedIndex!=0)unityImage.SelectedIndex=0;
        quality.Enabled=unityImage.Enabled && unityImage.SelectedIndex==1;
        pages[2].Invalidate();
        withBundles.Enabled=!unityDiff.Checked;
        withBundles.Text=unityDiff.Checked?"自动包含 Bundle":"一并打包 Bundle";
        Invalidate();
    }
    readonly CheckBox agent=new CheckBox();
    void ResetPage() {
        if(page==11){ResetProfile();return;}
        var defaults=new StoragePaths();defaults.Normalize();
        LoadPage(defaults,page);
        if(pages[page]!=null)pages[page].Viewport.AutoScrollPosition=Point.Empty;
    }
    void LoadRpgImages(StoragePaths input) {
        deltaMode.SelectedIndex=input.deltaMode;level.SelectedIndex=Array.IndexOf(Presets.Levels,input.level);workers.Value=input.workers;shared.Checked=input.share && (editingProfile==null || editingProfile.id!="lan");
        imageReencode.Checked=input.imageReencode;
        int index=Array.IndexOf(StoragePaths.Formats,input.imageFormat);
        imageFormat.SelectedIndex=index<0?4:index;
        method.Value=input.webpMethod;webQuality.Value=input.webpQuality;UpdateImageOptions();
    }
    void LoadRpgAudio(StoragePaths input) {
        audioCodec.SelectedIndex=input.audioCodec=="opus"?1:0;
        audioQuality.SelectedIndex=input.audioQuality-1; opusRate.SelectedIndex=Array.IndexOf(StoragePaths.OpusRates,input.opusRate);
    }
    void LoadRpgVideo(StoragePaths input) {
        videoCodec.SelectedIndex=input.videoCodec=="hevc"?1:0;
        av1Preset.Value=input.av1Preset; av1Crf.Value=input.av1Crf;
        hevcPreset.SelectedIndex=Array.IndexOf(StoragePaths.HevcPresets,input.hevcPreset); hevcCrf.Value=input.hevcCrf;
    }
    void LoadPage(StoragePaths input,int n) {
        if(n==10)lanLogin.Checked=false;
        if(n==6)agent.Checked=input.agent;
        if(n==0){theme.SelectedIndex=Array.IndexOf(modes,input.theme);updates.Checked=input.updates;twice.Checked=input.doubleClick;path.Text=locked?savedPath:DisplayPath(input);runtimePath.Text=locked?savedRuntime:DisplayPath(input,true);}
        if(n==1){rpgDiffcut.Checked=input.rpgDiffcut;LoadRpgImages(input);audioEnabled.Checked=input.audioEnabled;videoEnabled.Checked=input.videoEnabled;}
        if(n==7){kiriWorkers.Value=input.kiriWorkers;kiriLevel.Value=input.kiriLevel;kiriDelta.Checked=input.kiriDelta;kiriFormat.SelectedIndex=input.kiriHigh?1:0;kiriPimg.Checked=input.kiriPimg;kiriAudioEnabled.Checked=input.kiriAudioEnabled;kiriVideoEnabled.Checked=input.kiriVideoEnabled;}
        if(n==8){LoadRpgAudio(input);customRate.Checked=input.godotCustomRate;godotRate.Value=input.godotOpusRate;}
        if(n==9){
            LoadRpgVideo(input);
            godotVideo.SelectedIndex=Array.IndexOf(StoragePaths.GodotVideos,input.godotLastVideo)-1;
            godotTheoraQuality.Value=input.godotTheoraQuality;
            godotAv1Preset.Value=input.godotAv1Preset; godotAv1Crf.Value=input.godotAv1Crf;
            customQuality.Checked=input.godotCustomQuality;customPreset.Checked=input.godotCustomPreset;customCrf.Checked=input.godotCustomCrf;
        }
        if(n==4){ntfs.SelectedIndex=Array.IndexOf(ntfsModes,input.ntfs);optLzx.Checked=input.lzx;}
        if(n==5){deltaWorkers.SelectedIndex=StoragePaths.ValidDeltaWorkers(input.deltaWorkers);deltaReuse.Checked=input.deltaReuse;deltaDirect.Checked=input.deltaDirect;webpCompensation.Checked=input.webpCompensation;}
        if(n==3){
            optRuntime.Checked=input.godotShareRuntime;optExtraMP3.Checked=input.godotExtraMP3;godotLossyQuality.Value=input.godotLossyQuality;optSkipProject.Checked=input.godotSkipProject;optDelta.Checked=input.godotDelta;
            godotDiffcut.Checked=input.godotDiffcut;godotAudioEnabled.Checked=input.godotAudioEnabled;godotVideoEnabled.Checked=input.godotVideo!="keep";
            godotImageFormat.SelectedIndex=(input.godotWebpEnabled?1:0)|(input.godotLossy?2:0);godotWorkers.Value=input.godotWorkers;
            godotWebpMethod.Value=input.godotWebpMethod; godotWebpQuality.Value=input.godotWebpQuality;
        }
        UpdateMedia();
        if(n==2){unityDiff.Checked=input.unityDiff;withBundles.Checked=input.withBundles;unity.SelectedIndex=input.unity%2;unityImage.SelectedIndex=input.unity/2;quality.Value=input.quality;threads.Value=input.threads;}
    }
    StoragePaths ReadControls() {
            var next=new StoragePaths {agent=agent.Checked,game=path.Text,runtime=runtimePath.Text,theme=modes[theme.SelectedIndex],updates=updates.Checked,doubleClick=twice.Checked,
                rpgDiffcut=rpgDiffcut.Checked,godotDiffcut=godotDiffcut.Checked,deltaMode=deltaMode.SelectedIndex,share=shared.Checked,level=Presets.Levels[level.SelectedIndex],workers=(int)workers.Value,deltaWorkers=deltaWorkers.SelectedIndex,deltaReuse=deltaReuse.Checked,deltaDirect=deltaDirect.Checked,webpCompensation=webpCompensation.Checked,
                imageFormat=StoragePaths.Formats[imageFormat.SelectedIndex],imageReencode=imageReencode.Checked,webpMethod=(int)method.Value,webpQuality=(int)webQuality.Value,
                videoEnabled=videoEnabled.Checked,videoCodec=videoCodec.SelectedIndex==1?"hevc":"av1",
                audioEnabled=audioEnabled.Checked,audioCodec=audioCodec.SelectedIndex==1?"opus":"vorbis",
                audioQuality=audioQuality.SelectedIndex+1,opusRate=StoragePaths.OpusRates[opusRate.SelectedIndex],
                av1Preset=(int)av1Preset.Value,av1Crf=(int)av1Crf.Value,hevcPreset=StoragePaths.HevcPresets[hevcPreset.SelectedIndex],hevcCrf=(int)hevcCrf.Value,
                kiriLevel=(int)kiriLevel.Value,kiriWorkers=(int)kiriWorkers.Value,kiriHigh=kiriFormat.SelectedIndex==1,kiriDelta=kiriDelta.Checked,kiriPimg=kiriPimg.Checked,
                kiriAudioEnabled=kiriAudioEnabled.Checked,kiriVideoEnabled=kiriVideoEnabled.Checked,
                godotShareRuntime=optRuntime.Checked,godotExtraMP3=optExtraMP3.Checked,godotLossy=GodotLossyOn,godotLossyQuality=(int)godotLossyQuality.Value,lzx=optLzx.Checked,godotSkipProject=optSkipProject.Checked,godotDelta=optDelta.Checked,
                godotAudioEnabled=godotAudioEnabled.Checked,godotOpusRate=(int)godotRate.Value,godotCustomRate=customRate.Checked,
                godotCustomPreset=customPreset.Checked,godotCustomCrf=customCrf.Checked,godotCustomQuality=customQuality.Checked,
                godotWebpEnabled=GodotLosslessOn,godotLastVideo=GodotVideoMode,
                godotVideo=godotVideoEnabled.Checked?GodotVideoMode:"keep",godotWorkers=(int)godotWorkers.Value,
                godotTheoraQuality=(int)godotTheoraQuality.Value,godotAv1Preset=(int)godotAv1Preset.Value,godotAv1Crf=(int)godotAv1Crf.Value,
                godotWebpMethod=(int)godotWebpMethod.Value,godotWebpQuality=(int)godotWebpQuality.Value,
                ntfs=ntfsModes[ntfs.SelectedIndex],unity=unity.SelectedIndex+2*unityImage.SelectedIndex,unityDiff=unityDiff.Checked,withBundles=withBundles.Checked,quality=(int)quality.Value,threads=(int)threads.Value};
            next.Normalize(); return next;
    }
    void SaveSettings() {
        try {
            var next=ReadControls();
            if(!repack && editingProfile==null){next.CommitCompression(profiles);if(originalLogin!=lanLogin.Checked){
                try{LanHost.ApplyLogin(lanLogin.Checked);}catch(Exception e){SelectPage(10);MessageBox.Show(this,"其他设置已保存，自启设置失败："+e.Message,Text);return;}
            }}
            Result=next;DialogResult=DialogResult.OK;
        } catch(Exception ex){SelectPage(0);MessageBox.Show(this,ex.Message,Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
    }
    void ToggleCompression() {
        compressionExpanded=!compressionExpanded;
        foreach(int n in children)tabs[n].Visible=compressionExpanded;
        tabs[5].Top=compressionExpanded?361:214;
        compression.Glyph=compressionExpanded?"down":"right";
        compression.AccessibleDescription=compressionExpanded?"收起压缩参数二级选项":"展开压缩参数二级选项";
        if(!compressionExpanded && Array.IndexOf(children,page)>=0)SelectPage(0);
        else compression.Invalidate();
    }
    void SelectPage(int n) {
        if(n==11 && profiles!=null)CaptureActive(ReadControls());
        page=n;wheelRemainder=0;
        foreach(var c in profileControls)c.Visible=n==11;
        if(n==11)RefreshProfiles(SelectedProfile??profiles.Current);
        agent.Visible=n==6;lanLogin.Visible=n==10 && !repack;
        compression.StyleKey=Array.IndexOf(children,n)>=0?"active":"quiet";
        compression.Invalidate();
        for(int i=0;i<tabs.Length;i++){tabs[i].StyleKey=n==i?"active":"quiet";tabs[i].Invalidate();}
        runtimePath.Visible=resetRuntime.Visible=browseRuntime.Visible=n==0;
        permissions.Visible=theme.Visible=updates.Visible=twice.Visible=path.Visible=browse.Visible=defaultPath.Visible=resetPath.Visible=n==0;
        UpdateMedia();
        foreach(int id in children)pages[id].Viewport.Visible=id==n;
        rpgDiffcut.Visible=n==1;unityDiff.Visible=n==2;godotDiffcut.Visible=n==3;kiriDelta.Visible=n==7;
        deltaWorkers.Visible=deltaReuse.Visible=deltaDirect.Visible=webpCompensation.Visible=n==5;
        Invalidate();
    }
    void RefreshMedia(object sender,EventArgs args){UpdateMedia();}
    bool GodotLosslessOn { get { return (godotImageFormat.SelectedIndex&1)!=0; } }
    bool GodotLossyOn { get { return (godotImageFormat.SelectedIndex&2)!=0; } }
    void UpdateMedia() {
        ntfs.Enabled=!optLzx.Checked;
        optExtraMP3.Enabled=godotAudioEnabled.Checked;
        optDelta.Enabled=godotDiffcut.Checked;
        godotWebpMethod.Enabled=godotWebpQuality.Enabled=GodotLosslessOn;
        godotLossyQuality.Enabled=GodotLossyOn;
        godotRate.Enabled=customRate.Checked;
        godotTheoraQuality.Enabled=customQuality.Checked;
        godotAv1Preset.Enabled=customPreset.Checked;godotAv1Crf.Enabled=customCrf.Checked;
        kiriLevel.Enabled=kiriFormat.SelectedIndex==1;
        if(pages[page]!=null)pages[page].RefreshRows();
        Invalidate();
    }
    void Place(Control c,int x,int y,int w) {
        c.SetBounds(x,y,w,39);Controls.Add(c);
    }
    TileButton ButtonAt(string label,string style,int x,int y,int w,Action run) {
        var b=new TileButton(label,style,null,run);Place(b,x,y,w);return b;
    }
    void DiffcutSwitch(CheckBox box,string id,string scope) {
        Check(box,"启用 Diffcut",39);
        box.Name=id;
        box.SetBounds(551,39,130,36);
        box.AccessibleName="启用 Diffcut · "+scope;
        box.AccessibleDescription="关闭时仅停用"+scope+"，保留其他压缩设置。";
    }
    void Check(CheckBox c,string label,int y) {
        c.BackColor=Color.Transparent;c.Text=label;c.Cursor=Cursors.Hand;Place(c,218,y,459);
    }
    protected override void Dispose(bool disposing) {
        if(disposing) {if(wheelRegistered){Application.RemoveMessageFilter(this);wheelRegistered=false;}if(!checking.IsCancellationRequested)checking.Cancel();checking.Dispose();watch.Dispose();section.Dispose();heading.Dispose();small.Dispose();}
        base.Dispose(disposing);
    }
    protected override void OnPaintBackground(PaintEventArgs e) {
        base.OnPaintBackground(e);if(ink==null)return;
        var g=e.Graphics;g.SmoothingMode=SmoothingMode.AntiAlias;
        int shift=repack?160:0;
        Ink.Fill(g,ink.Paper,new Rectangle(182-shift,22,530,ClientSize.Height-103),18,ink.Line);
        if(!repack) {
            Ink.Write(g,editingProfile==null?"设置":"编辑预设",heading,new Rectangle(37,15,130,33),ink.Text);
            if(editingProfile==null)Ink.Star(g,103,32,8,ink.Gold);
            if(editingProfile==null)Ink.Write(g,updateStatus,small,new Rectangle(28,395,151,22),ink.Muted);
        }
        Ink.Write(g,repack?"Unity  ·  本次重打包":tips[page],heading,new Rectangle(217-shift,40,page==1 || page==2 || page==3 || page==7?330:460,36),ink.Text);
        Action<string,int> label=(s,y)=>Ink.Write(g,s,Font,new Rectangle(218-shift,y,200,40),ink.Text);
        Action<string,int> note=(s,y)=>Ink.Write(g,s,small,new Rectangle(218-shift,y,465,24),ink.Muted);
        if(page==11){PaintProfiles(g);}
        else if(page==10){
            note("登录 Windows 后仅在托盘接收，不打开游戏库。",142);
            note("已绑定的手机发来任务时，自动启动裁剪并回传结果。",170);
            Ink.Write(g,"后台接收",section,new Rectangle(218,222,420,34),ink.Violet);
            note("关闭游戏库或设备页不会停收。双击托盘图标可返回游戏库。",263);
            note("关闭自启只影响下次登录。要立即停收，请使用托盘菜单。",291);
            note("首次联网请允许 Windows 防火墙访问。",347);
        } else if(page==6) {
            Ink.Write(g,"首次点击时加载独立组件，缺失时自动下载。",Font,new Rectangle(218,192,470,36),ink.Text);
            Ink.Write(g,"左键聊天，右键配置 API 或关闭助手。",Font,new Rectangle(218,152,470,36),ink.Text);
            Ink.Write(g,"发送时会将对话和查询到的游戏信息交给所配置的服务。",small,new Rectangle(218,240,470,50),ink.Muted);
        } else if(page==0) {
            label("外观主题",96);
            note("默认游戏库（启动器旁的 game 文件夹）",229);
            Ink.Fill(g,ink.Field,new Rectangle(216,254,328,37),9);
            note("当前游戏库路径（可输入或浏览）",301);
            Ink.Fill(g,ink.Field,new Rectangle(216,326,362,37),9);
            note("公共运行库路径（NW.js）",373);
            Ink.Fill(g,ink.Field,new Rectangle(216,398,260,37),9);
            note(locked?"处理或启动期间暂不能切换目录。":"切换路径不会搬移文件。已有共享游戏需选择包含原运行库的目录。",442);
        } else if(page==5) {
            label("差分图片加载线程数",84);
            note("MV / MZ：0 关闭并行，推荐 2。重启游戏生效。",128);
            note(deltaReuse.AccessibleDescription,205);
            note("尝试把差分像素直接交给游戏，省去 PNG 重编码和再解码。",286);
            note("若画面异常，关闭后重启游戏。",308);
            note("针对 NW.js 原生算法对不同图像格式的处理差异",375);
            note("（通常肉眼看不出区别），对 WebP 进行像素级还原补偿。",397);
            note("仅对 WebP 生效，会造成额外性能开销。默认关闭。",419);
            note("支持 MV 1.6。重启游戏生效，运行环境不兼容时沿用原加载。",441);
        }
    }
}
