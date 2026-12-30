using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Forms;

internal sealed partial class SettingsDialog : Form, IMessageFilter {
    Ink ink;
    readonly Pick ntfs=new Pick("开启","auto","关闭") {Name="NtfsCompression"};
    static readonly string[] ntfsModes={"on","auto","off"};
    readonly Pick theme=new Pick("跟随系统","白天","黑夜"), level=new Pick(Presets.Rpg), unity=new Pick(Presets.Unity);
    readonly CheckBox rpgDiffcut=new CheckBox(), godotDiffcut=new CheckBox();
    readonly CheckBox unityDiff=new CheckBox(), withBundles=new CheckBox(), audioEnabled=new CheckBox(), deltaDirect=new CheckBox();
    readonly CheckBox videoEnabled=new CheckBox();
    readonly Pick videoCodec=new Pick("AV1","H.265");
    readonly Pick audioCodec=new Pick("Vorbis","Opus"), opusRate=new Pick("128 / 64 kbps","160 / 80 kbps","192 / 96 kbps","256 / 128 kbps");
    readonly Pick hevcPreset=new Pick(StoragePaths.HevcPresets);
    readonly NumericUpDown av1Preset=new NumericUpDown(), av1Crf=new NumericUpDown(), hevcCrf=new NumericUpDown();
    readonly Pick godotVideo=new Pick("Theora · 帧间","AV1 · DCTool 扩展");
    string GodotVideoMode { get { return StoragePaths.GodotVideos[godotVideo.SelectedIndex+1]; } }
    readonly NumericUpDown godotWorkers=new NumericUpDown(), godotTheoraQuality=new NumericUpDown(), godotAv1Preset=new NumericUpDown(), godotAv1Crf=new NumericUpDown();
    readonly NumericUpDown godotWebpMethod=new NumericUpDown(), godotWebpQuality=new NumericUpDown();
    readonly CheckBox optExtraMP3=new CheckBox(),optLossy=new CheckBox(),optLzx=new CheckBox(),optSkipProject=new CheckBox(),optDelta=new CheckBox();
    readonly CheckBox godotAudioEnabled=new CheckBox(), godotVideoEnabled=new CheckBox(), godotWebpEnabled=new CheckBox();
    readonly CheckBox customRate=new CheckBox(), customPreset=new CheckBox(), customCrf=new CheckBox(), customQuality=new CheckBox();
    readonly NumericUpDown godotRate=new NumericUpDown(),kiriWorkers=new NumericUpDown(),kiriLevel=new NumericUpDown();
    readonly CheckBox kiriAudioEnabled=new CheckBox(), kiriVideoEnabled=new CheckBox();
    readonly CheckBox kiriDelta=new CheckBox(), kiriPimg=new CheckBox(), kiriHigh=new CheckBox();
    readonly int[] children={1,2,3,7,8,9,4};
    readonly Pick audioQuality=new Pick("Q1 · 最小体积","Q2 · 空间优先","Q3 · 紧凑","Q4 · 节省空间","Q5 · 均衡","Q6 · 高音质","Q7 · 高保真（推荐）","Q8 · 更高保真","Q9 · 最高保真");
    readonly Pick deltaWorkers=new Pick("0 · 关闭并行","1","2 · 推荐","3","4");
    readonly Pick deltaMode=new Pick("兼容 · XOR","掩码 · 快速","掩码 · 体积优先");
    readonly Pick imageFormat=new Pick("无损 PNG","有损 PNG","无损 WebP","有损 WebP","auto");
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
    readonly string[] tips={"界面与游戏库","RPG Maker  ·  压缩参数","Unity  ·  容器与纹理","Godot  ·  压缩参数","其他  ·  磁盘压缩","运行性能","agent  ·  游戏库助手","Kirikiri  ·  压缩参数","音频压缩","视频压缩","局域网","预设"};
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
        Check(updates,"启动时在后台检查新版和公告",158);Check(twice,"双击游戏头像或名称启动游戏",190);twice.Width=326;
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
        deltaMode.Name="DeltaMode";Place(deltaMode,462,391,216);
        Place(level,462,128,216); Number(workers,170,16);
        Place(imageFormat,462,212,216);Number(method,254,6);Number(webQuality,296,100);
        imageFormat.Name="ImageFormat";method.Name="WebPMethod";webQuality.Name="WebPQuality";
        method.Minimum=webQuality.Minimum=0;
        imageFormat.Changed=UpdateImageOptions;
        Check(imageReencode,"图像重编码（已锁定）",426);
        imageReencode.Name="ImageReencode";
        imageReencode.Enabled=false;imageReencode.TabStop=false;imageReencode.AutoCheck=false;
        imageReencode.Cursor=Cursors.Default;
        imageReencode.AccessibleDescription="开启后将存储编码差分，体积无明显减小，性能开销大幅增加。";
        Check(shared,"从游戏提取并共享 NW.js（测试）",354);
        Check(audioEnabled,"启用音频压缩",0); audioEnabled.Name="AudioEnabled";
        Check(videoEnabled,"启用视频压缩",0); videoEnabled.Name="VideoEnabled";
        BuildRpg();
        DiffcutSwitch(rpgDiffcut,"RpgDiffcut","RPG Maker 图片差分与图集");
        DiffcutSwitch(godotDiffcut,"GodotDiffcut","Godot PCK 相同资源去重");
        rpgDiffcut.CheckedChanged+=(s,e)=>UpdateImageOptions();
        godotDiffcut.CheckedChanged+=RefreshMedia;
        audioCodec.Name="AudioCodec";audioQuality.Name="AudioQuality";opusRate.Name="OpusRate";
        Place(audioCodec,218,155,190);Place(audioQuality,422,155,256);Place(opusRate,422,155,256);
        videoCodec.Name="VideoCodec";Place(videoCodec,218,155,190);
        hevcPreset.Name="HevcPreset";Place(hevcPreset,422,155,126);
        SetupNumber(av1Preset,"Av1Preset",434,165,103,4,12);
        SetupNumber(av1Crf,"Av1Crf",574,165,92,0,63);
        SetupNumber(hevcCrf,"HevcCrf",574,165,92,0,51);
        audioCodec.Changed=videoCodec.Changed=UpdateMedia;
        audioEnabled.CheckedChanged+=RefreshMedia;videoEnabled.CheckedChanged+=RefreshMedia;
        Option(godotAudioEnabled,"GodotAudioEnabled","启用音频压缩",218,285,215);
        Option(godotVideoEnabled,"GodotVideoEnabled","启用视频压缩",462,285,215);
        Option(optLossy,"GodotLossy","有损图片 Q72",218,333,218);
        Option(optExtraMP3,"GodotExtraMP3","MP3 压缩（需音频）",450,333,248);
        Option(optLzx,"StaticLzx","启用 LZX 静态资源压缩",218,219,454);
        Option(optSkipProject,"GodotSkipProject","询问排除附带工程",450,369,246);
        Option(optDelta,"GodotDelta","CTEX 差分（需去重）",218,369,225);
        foreach(var c in new[]{optExtraMP3,optDelta,optLossy,optLzx,optSkipProject})c.Height=34;
        Option(godotWebpEnabled,"GodotWebpEnabled","单层 CTEX · 无损 WebP",218,86,350);
        SetupNumber(godotWorkers,"GodotWorkers",563,217,103,1,16);
        SetupNumber(godotWebpMethod,"GodotWebpMethod",343,147,88,0,6);
        SetupNumber(godotWebpQuality,"GodotWebpQuality",579,147,87,0,100);
        Option(customRate,"CustomRate","自定义码率  ·  24–128 kbps",218,316,300);
        SetupNumber(godotRate,"GodotOpusRate",563,326,103,24,128);
        godotVideo.Name="GodotVideo";Place(godotVideo,218,305,196);
        godotVideo.Changed=UpdateMedia;
        Option(customQuality,"CustomQuality","质量",424,305,86);
        Option(customPreset,"CustomPreset","Preset",424,305,86);
        Option(customCrf,"CustomCrf","CRF",424,348,86);
        SetupNumber(godotTheoraQuality,"GodotTheoraQuality",550,315,116,0,10);
        SetupNumber(godotAv1Preset,"GodotAv1Preset",550,315,116,4,12);
        SetupNumber(godotAv1Crf,"GodotAv1Crf",550,358,116,0,63);
        SetupNumber(kiriWorkers,"KiriWorkers",563,102,103,1,8);
        Option(kiriHigh,"KiriHigh","使用 LZ4 高压缩模式",218,142,308);
        SetupNumber(kiriLevel,"KiriLevel",563,152,103,3,12);
        DiffcutSwitch(kiriDelta,"KiriDelta","Kirikiri 图片差分与重复数据合并");
        kiriDelta.CheckedChanged+=RefreshMedia;
        Option(kiriPimg,"KiriPimg","压缩外置 PIMG 文件",218,268,440);
        Option(kiriAudioEnabled,"KiriAudioEnabled","启用音频压缩",218,329,215);
        Option(kiriVideoEnabled,"KiriVideoEnabled","启用视频压缩",462,329,215);
        Place(unity,420,84,258);Number(quality,161,255);Number(threads,211,16);
        Check(withBundles,"一并打包 Bundle",287);withBundles.Name="WithBundles";withBundles.Width=190;
        DiffcutSwitch(unityDiff,"UnityDiff","Unity 图片差分（实验性）");

        Presets.UnityWarnings(this,unity,unityDiff);
        unity.Changed=UpdateUnity;
        unityDiff.CheckedChanged+=(s,e)=>UpdateUnity();
        Place(ntfs,462,84,216);
        deltaWorkers.Name="DeltaWorkers";Place(deltaWorkers,462,84,216);
        Check(deltaDirect,"RGBA 直传（实验性，仅 MV）",221);deltaDirect.Name="DeltaDirect";
        Check(webpCompensation,"WebP 补偿",326);webpCompensation.Name="WebPCompensation";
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
            if(!repack && !wheelRegistered){Application.AddMessageFilter(this);wheelRegistered=true;}
        };
        watch.Tick+=(s,e)=>Apply(false);
    }
    void Apply(bool force) {
        bool dark=Ink.Dark(modes[theme.SelectedIndex]);
        if(!force && ink!=null && ink.Night==dark)return;
        ink=new Ink(dark);ink.Apply(this);ThemeRpg();ThemeProfiles();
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
        level.Enabled=deltaMode.Enabled=rpgDiffcut.Checked && imageReencode.Checked;sheet.Invalidate();
        Invalidate();
    }
    void UpdateUnity() {
        unity.SetLosslessOnly(unityDiff.Checked);
        quality.Enabled=!unityDiff.Checked && unity.SelectedIndex>=2;
        threads.Enabled=true;
        withBundles.Enabled=!unityDiff.Checked;
        withBundles.Text=unityDiff.Checked?"自动包含 Bundle":"一并打包 Bundle";
        Invalidate();
    }
    readonly CheckBox agent=new CheckBox();
    void ResetPage() {
        if(page==11){ResetProfile();return;}
        var defaults=new StoragePaths();defaults.Normalize();
        LoadPage(defaults,page);
    }
    void LoadRpgImages(StoragePaths input) {
        deltaMode.SelectedIndex=input.deltaMode;level.SelectedIndex=Array.IndexOf(Presets.Levels,input.level);workers.Value=input.workers;shared.Checked=input.share;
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
        if(n==7){kiriWorkers.Value=input.kiriWorkers;kiriLevel.Value=input.kiriLevel;kiriDelta.Checked=input.kiriDelta;kiriHigh.Checked=input.kiriHigh;kiriPimg.Checked=input.kiriPimg;kiriAudioEnabled.Checked=input.kiriAudioEnabled;kiriVideoEnabled.Checked=input.kiriVideoEnabled;}
        if(n==8){LoadRpgAudio(input);customRate.Checked=input.godotCustomRate;godotRate.Value=input.godotOpusRate;}
        if(n==9){
            LoadRpgVideo(input);
            godotVideo.SelectedIndex=Array.IndexOf(StoragePaths.GodotVideos,input.godotLastVideo)-1;
            godotTheoraQuality.Value=input.godotTheoraQuality;
            godotAv1Preset.Value=input.godotAv1Preset; godotAv1Crf.Value=input.godotAv1Crf;
            customQuality.Checked=input.godotCustomQuality;customPreset.Checked=input.godotCustomPreset;customCrf.Checked=input.godotCustomCrf;
        }
        if(n==4){ntfs.SelectedIndex=Array.IndexOf(ntfsModes,input.ntfs);optLzx.Checked=input.lzx;}
        if(n==5){deltaWorkers.SelectedIndex=StoragePaths.ValidDeltaWorkers(input.deltaWorkers);deltaDirect.Checked=input.deltaDirect;webpCompensation.Checked=input.webpCompensation;}
        if(n==3){
            optExtraMP3.Checked=input.godotExtraMP3;optLossy.Checked=input.godotLossy;optSkipProject.Checked=input.godotSkipProject;optDelta.Checked=input.godotDelta;
            godotDiffcut.Checked=input.godotDiffcut;godotAudioEnabled.Checked=input.godotAudioEnabled;godotVideoEnabled.Checked=input.godotVideo!="keep";
            godotWebpEnabled.Checked=input.godotWebpEnabled;godotWorkers.Value=input.godotWorkers;
            godotWebpMethod.Value=input.godotWebpMethod; godotWebpQuality.Value=input.godotWebpQuality;
        }
        UpdateMedia();
        if(n==2){unityDiff.Checked=input.unityDiff;withBundles.Checked=input.withBundles;unity.SelectedIndex=input.unity;quality.Value=input.quality;threads.Value=input.threads;}
    }
    StoragePaths ReadControls() {
            var next=new StoragePaths {agent=agent.Checked,game=path.Text,runtime=runtimePath.Text,theme=modes[theme.SelectedIndex],updates=updates.Checked,doubleClick=twice.Checked,
                rpgDiffcut=rpgDiffcut.Checked,godotDiffcut=godotDiffcut.Checked,deltaMode=deltaMode.SelectedIndex,share=shared.Checked,rgssDelta=false,level=Presets.Levels[level.SelectedIndex],workers=(int)workers.Value,deltaWorkers=deltaWorkers.SelectedIndex,deltaDirect=deltaDirect.Checked,webpCompensation=webpCompensation.Checked,
                imageFormat=StoragePaths.Formats[imageFormat.SelectedIndex],imageReencode=imageReencode.Checked,webpMethod=(int)method.Value,webpQuality=(int)webQuality.Value,
                videoEnabled=videoEnabled.Checked,videoCodec=videoCodec.SelectedIndex==1?"hevc":"av1",
                audioEnabled=audioEnabled.Checked,audioCodec=audioCodec.SelectedIndex==1?"opus":"vorbis",
                audioQuality=audioQuality.SelectedIndex+1,opusRate=StoragePaths.OpusRates[opusRate.SelectedIndex],
                av1Preset=(int)av1Preset.Value,av1Crf=(int)av1Crf.Value,hevcPreset=StoragePaths.HevcPresets[hevcPreset.SelectedIndex],hevcCrf=(int)hevcCrf.Value,
                kiriLevel=(int)kiriLevel.Value,kiriWorkers=(int)kiriWorkers.Value,kiriHigh=kiriHigh.Checked,kiriDelta=kiriDelta.Checked,kiriPimg=kiriPimg.Checked,
                kiriAudioEnabled=kiriAudioEnabled.Checked,kiriVideoEnabled=kiriVideoEnabled.Checked,
                godotExtraMP3=optExtraMP3.Checked,godotLossy=optLossy.Checked,lzx=optLzx.Checked,godotSkipProject=optSkipProject.Checked,godotDelta=optDelta.Checked,
                godotAudioEnabled=godotAudioEnabled.Checked,godotOpusRate=(int)godotRate.Value,godotCustomRate=customRate.Checked,
                godotCustomPreset=customPreset.Checked,godotCustomCrf=customCrf.Checked,godotCustomQuality=customQuality.Checked,
                godotWebpEnabled=godotWebpEnabled.Checked,godotLastVideo=GodotVideoMode,
                godotVideo=godotVideoEnabled.Checked?GodotVideoMode:"keep",godotWorkers=(int)godotWorkers.Value,
                godotTheoraQuality=(int)godotTheoraQuality.Value,godotAv1Preset=(int)godotAv1Preset.Value,godotAv1Crf=(int)godotAv1Crf.Value,
                godotWebpMethod=(int)godotWebpMethod.Value,godotWebpQuality=(int)godotWebpQuality.Value,
                ntfs=ntfsModes[ntfs.SelectedIndex],unity=unity.SelectedIndex,unityDiff=unityDiff.Checked,withBundles=withBundles.Checked,quality=(int)quality.Value,threads=(int)threads.Value};
            next.Normalize(); return next;
    }
    void SaveSettings() {
        try {
            var next=ReadControls();
            if(!repack && editingProfile==null){CaptureActive(next);next.profiles=profiles;next.Save();if(originalLogin!=lanLogin.Checked){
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
        unityDiff.Visible=withBundles.Visible=unity.Visible=quality.Visible=threads.Visible=n==2;

        ntfs.Visible=optLzx.Visible=n==4;
        deltaWorkers.Visible=deltaDirect.Visible=webpCompensation.Visible=n==5;
        Invalidate();
    }
    void RefreshMedia(object sender,EventArgs args){UpdateMedia();}
    void Option(CheckBox c,string id,string label,int x,int y,int width) {
        Check(c,label,y);c.Name=id;c.Left=x;c.Width=width;c.CheckedChanged+=RefreshMedia;
    }
    void UpdateMedia() {
        bool audio=page==8,video=page==9,godot=page==3,kiri=page==7;
        ntfs.Enabled=!optLzx.Checked;optLzx.Visible=page==4;
        rpgDiffcut.Visible=viewport.Visible=page==1;
        godotDiffcut.Visible=godot;
        optExtraMP3.Visible=optLossy.Visible=optSkipProject.Visible=optDelta.Visible=godot;
        optExtraMP3.Enabled=godotAudioEnabled.Checked;
        optDelta.Enabled=godotDiffcut.Checked;
        audioCodec.Visible=audio;
        audioQuality.Visible=audio && audioCodec.SelectedIndex==0;
        opusRate.Visible=audio && audioCodec.SelectedIndex==1;
        videoCodec.Visible=video;
        av1Preset.Visible=av1Crf.Visible=video && videoCodec.SelectedIndex==0;
        hevcPreset.Visible=hevcCrf.Visible=video && videoCodec.SelectedIndex==1;
        godotAudioEnabled.Visible=godotVideoEnabled.Visible=godotWebpEnabled.Visible=godot;
        godotWebpMethod.Visible=godotWebpQuality.Visible=godotWorkers.Visible=godot;
        godotWebpMethod.Enabled=godotWebpQuality.Enabled=godotWebpEnabled.Checked;
        godotRate.Visible=customRate.Visible=audio;godotRate.Enabled=customRate.Checked;
        godotVideo.Visible=video;
        godotTheoraQuality.Visible=customQuality.Visible=video && GodotVideoMode=="inter";
        godotAv1Preset.Visible=godotAv1Crf.Visible=customPreset.Visible=customCrf.Visible=video && GodotVideoMode=="av1";
        godotTheoraQuality.Enabled=customQuality.Checked;
        godotAv1Preset.Enabled=customPreset.Checked;godotAv1Crf.Enabled=customCrf.Checked;
        kiriWorkers.Visible=kiriHigh.Visible=kiriLevel.Visible=kiriPimg.Visible=kiriDelta.Visible=kiriAudioEnabled.Visible=kiriVideoEnabled.Visible=kiri;
        if(editingProfile!=null && editingProfile.id=="lan"){
            foreach(Control c in new Control[]{customRate,godotRate,godotVideo,customPreset,customCrf,customQuality,godotAv1Preset,godotAv1Crf,godotTheoraQuality})c.Visible=false;
        }
        kiriLevel.Enabled=kiriHigh.Checked;
        Invalidate();
    }
    void SetupNumber(NumericUpDown c,string name,int x,int y,int w,int min,int max) {
        c.Name=name;c.Minimum=min;c.Maximum=max;c.BorderStyle=BorderStyle.None;c.Tag="input";Place(c,x,y,w);c.Height=26;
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
        Action<int,int> field=(x,y)=>Ink.Fill(g,ink.Field,new Rectangle(x,y,678-x,38),9);
        Action<string,int,bool> group=(s,y,on)=>{
            Ink.Write(g,s,section,new Rectangle(218,y,335,34),ink.Violet);
            Ink.Write(g,on?"已启用":"未启用",small,new Rectangle(625,y,60,34),on?ink.Violet:ink.Muted);
        };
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
        } else if(page==1) {
            // The viewport owns the entire scrolling content.
        } else if(page==4) {
            label("NTFS 压缩",84);
            note("开启：所有新压缩副本。auto：仅未匹配引擎的游戏。",135);
            note("关闭：停用普通 NTFS 压缩。",161);
            using(var pen=new Pen(ink.Line))g.DrawLine(pen,218,202,678,202);
            note("覆盖普通 NTFS 选项，仅压缩程序、资源包、影音等静态文件。",264);
            note("跳过存档、配置、日志、缓存与未知类型，避免反复写入。",290);
            label("应用范围",334);
            note("仅用于 NTFS 卷的新压缩副本，不影响「原样加入」。",376);
            note("右侧「磁盘压缩」可只处理影音和资源包，支持单独解除。",402);
        } else if(page==5) {
            label("差分图片加载线程数",84);
            note("仅影响从工具启动的 MV / MZ 差分游戏。",137);
            note("0 关闭并行；2 推荐。线程越多，内存占用可能越高。",161);
            note("下次启动游戏时生效；旧版加载器可能不支持。",185);
            note("尝试把差分像素直接交给游戏，省去 PNG 重编码和再解码。",264);
            note("默认关闭。可能增加内存；若画面异常，关闭后重启游戏。",288);
            note("针对 NW.js 原生算法对不同图像格式的处理差异",366);
            note("（通常肉眼看不出区别），对 WebP 进行像素级还原补偿。",390);
            note("仅对 WebP 生效，会造成额外性能开销。默认关闭。",414);
            note("支持 MV 1.6。重启游戏生效，运行环境不兼容时沿用原加载。",438);
        } else if(page==7) {
            label("并发文件数  ·  1–8",92);field(551,92);field(551,142);
            note("高压缩等级 3–12。等级越高通常越慢，关闭后使用标准 LZ4。",186);
            note(kiriDelta.Checked?"Diffcut 已开启，比较标准 XP3 图片差分并合并重复数据。":"Diffcut 已关闭，保留 LZ4 压缩，各资源独立存储。",234);
            note("关闭后原样复制外置 PIMG，不影响包内资源。",304);
            note("有损转码：OGG Vorbis Q3、MP4 H.264、WebM VP9。",372);
            note("仅处理标准 XP3 和外置文件。导出保留转码版，原游戏不变。",399);
            note("受保护 XP3 仍整包无损压缩，解包沿用蓝匣核心。",435);
        } else if(page==8 || page==9) {
            bool audio=page==8;
            group("RPG Maker  ·  MV / MZ",83,audio?audioEnabled.Checked:videoEnabled.Checked);
            bool phone=editingProfile!=null && editingProfile.id=="lan";
            if(!phone)group(audio?"Godot  ·  Opus 配音":"Godot  ·  OGV",262,audio?godotAudioEnabled.Checked:godotVideoEnabled.Checked);
            using(var pen=new Pen(ink.Line))g.DrawLine(pen,218,249,678,249);
            label("编码器",115);
            if(audio) {
                Ink.Write(g,audioCodec.SelectedIndex==1?"目标码率  ·  双 / 单声道":"音质  ·  可变码率",Font,new Rectangle(422,115,256,40),ink.Text);
                note(audioCodec.SelectedIndex==1?"Opus 仅用于已验证的 NW.js，带循环标记的音频保留原件。":"Vorbis Q 值越高，通常保留的细节越多，体积也越大。",202);
                if(phone){note("在 RPG Maker 页开启音频压缩。手机任务不共享 NW.js。",270);return;}
                field(551,316);
                note("默认 32 kbps。仅处理兼容的 48 kHz 非循环单声道配音。",364);
                note("MP3 另行开启：4.7 转 Opus，4.6 保留 MP3（128/80 kbps）。",391);
            } else {
                Ink.Write(g,"Preset",Font,new Rectangle(422,115,126,40),ink.Text);
                Ink.Write(g,"CRF",Font,new Rectangle(562,115,115,40),ink.Text);
                if(videoCodec.SelectedIndex==0)Ink.Fill(g,ink.Field,new Rectangle(422,155,126,38),9);
                field(562,155);
                note(videoCodec.SelectedIndex==1?"H.265 仅处理 MP4，需已通过播放验证的 NW.js。":"AV1 支持 WebM / MP4，保留原音轨，跳过透明视频。",202);
                if(phone){note("在 RPG Maker 页开启视频压缩。不兼容的素材保留原片。",270);return;}
                field(538,305);
                if(GodotVideoMode=="av1")field(538,348);
                note(GodotVideoMode=="av1"?"AV1 支持无声或单条 Vorbis 音轨的 OGV，保留原音轨。":"帧间模式需独立 Theora 编码器，默认 Q6。",394);
            }
            note("在对应引擎页启用压缩。修改参数不会自动开启有损处理。",433);
        } else if(page==3) {
            label("压缩级别  ·  0–6",137);
            Ink.Write(g,"质量  ·  0–100",Font,new Rectangle(460,137,109,40),ink.Text);
            Ink.Fill(g,ink.Field,new Rectangle(331,137,112,38),9);field(567,137);
            note(godotDiffcut.Checked?"Diffcut 合并 PCK 内相同资源。无损 WebP 可单独开启。":"已关闭 PCK 去重。无损 WebP 仍按上方设置处理。",179);
            label("并发数  ·  1–16",207);field(551,207);
            using(var pen=new Pen(ink.Line))g.DrawLine(pen,218,268,678,268);
            note("磁盘压缩已移至「其他」，对所有引擎生效。",448);
        } else {
            label(repack?"压缩方案":"默认压缩方案",84);
            note(repack?"仅用于这次重打包。加载卡顿时建议选 LZ4HC 并关闭差分。":"默认 LZ4HC。LZMA 可能明显增加加载耗时。",126);
            label("Crunch 质量  ·  1–255",161);label("处理线程数  ·  1–16",211);
            foreach(int y in new[]{161,211})Ink.Fill(g,ink.Field,new Rectangle(551-shift,y,127,37),9);
            note(unityDiff.Checked?"差分使用无损 LZ4HC 或 LZMA，自动包含 Bundle。":repack?"Crunch 会有损重编码符合条件的纹理，无法恢复原画质。":"Crunch 仅用于松散资源，会有损重编码纹理。",253);
            Ink.Write(g,"线程数也用于还原和重打包。",small,new Rectangle(418-shift,287,270,39),ink.Muted);
            note(unityDiff.Checked?"Diffcut 图片差分为实验功能。运行需 WinFsp x64，导出时还原原包。":"已关闭图片差分。容器压缩和 Bundle 仍按上方设置处理。",repack?335:346);
        }
    }
}
