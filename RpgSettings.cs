using System;
using System.Collections.Generic;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class SettingsDialog {
    readonly Sheet[] pages=new Sheet[12];
    readonly Font section=Ink.Type(15,true);
    double wheelRemainder;
    bool wheelRegistered;

    // All compression pages share the RPG grid. Controls remain alive when their
    // row is filtered out, so changing codecs never overwrites an inactive value.
    sealed class Sheet : Panel {
        internal readonly Panel Viewport=new Panel {AutoScroll=true,Visible=false};
        readonly SettingsDialog owner;
        sealed class Row {
            internal int Top,Height;
            internal Func<bool> When;
            internal Action<Graphics,int> Draw;
            internal Control Left,Right;
        }
        readonly List<Row> rows=new List<Row>();
        Ink InkSet { get { return owner.ink; } }
        internal Sheet(SettingsDialog dialog,int id,string name) {
            owner=dialog;DoubleBuffered=true;Width=484;Name=name+"Sheet";
            Viewport.Name=name+"Scroll";
            Viewport.SetBounds(199,86,505,dialog.ClientSize.Height-184);
            Viewport.VerticalScroll.SmallChange=20;
            Viewport.Controls.Add(this);dialog.Controls.Add(Viewport);dialog.pages[id]=this;
        }
        void Add(int height,Action<Graphics,int> draw,Control left=null,Control right=null,Func<bool> when=null) {
            rows.Add(new Row{Height=height,When=when,Draw=draw,Left=left,Right=right});
            foreach(Control c in new[]{left,right})if(c!=null){
                c.TabIndex=Controls.Count;Controls.Add(c);
                var box=c as CheckBox;
                if(box!=null){box.BackColor=Color.Transparent;box.Cursor=Cursors.Hand;box.CheckedChanged+=owner.RefreshMedia;}
            }
        }
        internal void Title(Func<string> text,CheckBox status=null) {
            Add(42,(g,y)=>{
                Ink.Write(g,text(),owner.section,new Rectangle(19,y,391,34),InkSet.Violet);
                if(status!=null)Ink.Write(g,status.Checked?"已启用":"未启用",owner.small,new Rectangle(426,y,54,34),status.Checked?InkSet.Violet:InkSet.Muted);
            });
        }
        internal void Line() {
            Add(28,(g,y)=>{using(var pen=new Pen(InkSet.Line))g.DrawLine(pen,19,y+10,479,y+10);});
        }
        internal void Note(Func<string> text) {
            Add(26,(g,y)=>Ink.Write(g,text(),owner.small,new Rectangle(19,y,460,25),InkSet.Muted));
        }
        internal void Note(string text){Note(()=>text);}
        void Field(string label,Control c,string name,Func<bool> when,CheckBox toggle=null) {
            c.Name=name;c.AccessibleName=label;
            if(toggle!=null)toggle.Text=label;
            Add(46,(g,y)=>{
                if(toggle==null)Ink.Write(g,c.AccessibleName,owner.Font,new Rectangle(19,y,238,39),c.Enabled?InkSet.Text:InkSet.Muted);
                if(c is NumericUpDown)Ink.Fill(g,InkSet.Field,new Rectangle(352,y,127,38),9);
            },toggle,c,when);
        }
        internal void Choice(string label,Pick c,string name,Func<bool> when=null) {Field(label,c,name,when);}
        internal void Number(string label,NumericUpDown c,string name,int min,int max,Func<bool> when=null,CheckBox toggle=null) {
            c.Minimum=min;c.Maximum=max;c.BorderStyle=BorderStyle.None;c.Tag="input";
            Field(label+"  ·  "+min+"–"+max,c,name,when,toggle);
        }
        internal void Check(CheckBox c,string name,string text) {
            c.Name=name;c.Text=text;Add(42,null,c);
        }
        internal void Media(CheckBox audio,CheckBox video,string prefix,string scope) {
            Line();Title(()=>"媒体压缩  ·  "+scope);
            audio.Name=prefix+"AudioEnabled";video.Name=prefix+"VideoEnabled";
            audio.Text="启用音频压缩";video.Text="启用视频压缩";
            Add(44,null,audio,video);
        }
        internal void RefreshRows() {
            SuspendLayout();int y=0;
            foreach(var r in rows){
                bool show=r.When==null || r.When();r.Top=show?y:-1;
                if(r.Left!=null){
                    r.Left.Visible=show;
                    if(show)r.Left.SetBounds(19,y,r.Right==null?460:r.Right is CheckBox?226:310,39);
                }
                var c=r.Right;
                if(c!=null){
                    c.Visible=show;
                    if(show){
                        if(c is NumericUpDown)c.SetBounds(364,y+10,103,24);
                        else c.SetBounds(263,y,216,39);
                    }
                }
                if(show)y+=r.Height;
            }
            Height=y+16;ResumeLayout(false);Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);if(InkSet==null)return;
            e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
            foreach(var r in rows)if(r.Top>=0 && r.Draw!=null)r.Draw(e.Graphics,r.Top);
        }
    }
    void BuildCompressionPages() {
        var r=new Sheet(this,1,"Rpg");
        r.Title(()=>rpgDiffcut.Checked?"图像压缩  ·  差分开启":"图像压缩  ·  独立存储");
        r.Choice("图像格式",imageFormat,"ImageFormat");
        r.Number("WebP 压缩级别",method,"WebPMethod",0,6,()=>imageFormat.SelectedIndex>=2);
        r.Number("图像质量",webQuality,"WebPQuality",0,100,()=>imageFormat.SelectedIndex!=0);
        r.Number("处理线程数",workers,"RpgWorkers",1,16);
        r.Note(()=>new[]{"无损 PNG 保留原像素，仅在文件变小时替换。","有损 PNG 减少 RGB 色阶，保留透明度。画质损失不可逆。",
            "无损 WebP 保留原像素，部分运行库显示半透明边缘时有取整差异。",
            "有损 WebP 仅用于背景、图片等目录。画质损失不可逆。",
            "自动逐图选择无损格式。启用补偿压缩的半透明 WebP，游玩时请保持补偿开启。"}[imageFormat.SelectedIndex]);
        r.Note(()=>imageFormat.SelectedIndex==0?"无损 PNG 使用固定压缩级别，无需调整画质。":imageFormat.SelectedIndex==2 || imageFormat.SelectedIndex==4?"无损编码力度只影响压缩耗时和体积，不降低画质。":"有损模式下，质量值越高，保留的细节通常越多。");
        r.Line();r.Title(()=>"引擎选项  ·  RPG Maker");
        r.Check(shared,"ShareRuntime","从游戏提取并共享 NW.js（测试）");
        r.Check(imageReencode,"ImageReencode","图像重编码（已锁定）");
        imageReencode.Enabled=false;imageReencode.TabStop=false;imageReencode.AutoCheck=false;imageReencode.Cursor=Cursors.Default;
        imageReencode.AccessibleDescription="开启后将存储编码差分，体积无明显减小，性能开销大幅增加。";
        r.Choice("无损差分等级  ·  zlib",level,"Level");r.Choice("重编码方式",deltaMode,"DeltaMode");
        r.Note("不支持图集时改用无损差分。关闭差分后，图片独立保存。");
        r.Media(audioEnabled,videoEnabled,"","MV / MZ");r.Note("音频和视频均为有损压缩。可在左侧对应页面调整编码参数。");

        var u=new Sheet(this,2,"Unity");
        u.Title(()=>unityDiff.Checked?"图像压缩  ·  差分开启":"图像压缩  ·  独立存储");
        u.Choice("图像格式",unityImage,"UnityImageFormat");
        u.Number("Crunch 质量",quality,"UnityQuality",1,255);
        u.Number("处理线程数",threads,"UnityThreads",1,16);
        u.Note(()=>unityDiff.Checked?"差分与 Crunch 互斥。差分为实验功能，运行需 WinFsp x64。":"Crunch 有损重编码符合条件的松散纹理，画质损失不可逆。");
        u.Note("处理线程数也用于还原和重打包。");
        u.Line();u.Title(()=>"引擎选项  ·  Unity");
        u.Choice("容器压缩格式",unity,"UnityCodec");u.Check(withBundles,"WithBundles","一并打包 Bundle");
        u.Note(()=>unityDiff.Checked?"差分自动包含 Bundle，导出时还原原包。":"关闭差分不影响容器压缩和 Bundle 设置。");
        u.Note(repack?"仅用于本次重打包。加载卡顿时建议选 LZ4HC 并关闭差分。":"默认使用 LZ4HC。LZMA 可能明显增加加载耗时。");

        var g=new Sheet(this,3,"Godot");
        g.Title(()=>godotDiffcut.Checked?"图像压缩  ·  PCK 去重开启":"图像压缩  ·  PCK 去重关闭");
        g.Choice("图像格式",godotImageFormat,"GodotImageFormat");
        g.Number("WebP 压缩级别",godotWebpMethod,"GodotWebpMethod",0,6,()=>GodotLosslessOn);
        g.Number("无损编码力度",godotWebpQuality,"GodotWebpQuality",0,100,()=>GodotLosslessOn);
        g.Number("有损图像质量",godotLossyQuality,"GodotLossyQuality",1,100,()=>GodotLossyOn);
        g.Number("处理线程数",godotWorkers,"GodotWorkers",1,16);
        g.Note(()=>new[]{"不重编码图像。PCK 去重与 CTEX 差分仍按各自开关生效。","单层无损 CTEX 重压不降低画质，兼容的 GPU 纹理可无损压缩。",
            "仅重压兼容的 VP8 / VP8X 纹理。质量越高，保留细节通常越多。","无损与有损纹理分别处理，不重复编码。压缩级别只用于无损。"}[godotImageFormat.SelectedIndex]);
        g.Note(()=>GodotLossyOn?"有损重编码适用于 Godot 4.7 独立 PCK v4，画质损失不可逆。":GodotLosslessOn?"图像格式独立于 Diffcut，关闭去重不会关闭图像压缩。":"更改图像格式后，这里会显示对应的编码参数。");
        g.Line();g.Title(()=>"引擎选项  ·  Godot");
        g.Check(optDelta,"GodotDelta","启用 CTEX 差分（需开启 Diffcut 去重）");
        g.Check(optSkipProject,"GodotSkipProject","导入时询问是否排除附带工程");
        if(editingProfile==null) {
            g.Check(optRuntime,"GodotShareRuntime","新入库游戏共用 Godot 播放组件（实验）");
            g.Note("需从启动器运行。启动时临时复制组件，退出后清理，导出时自动补齐。");
        }
        g.Media(godotAudioEnabled,godotVideoEnabled,"Godot","Godot");
        g.Check(optExtraMP3,"GodotExtraMP3","同时压缩 MP3（需开启音频压缩）");
        g.Note("音频和视频均为有损压缩。可在左侧对应页面调整编码参数。");

        var k=new Sheet(this,7,"Kiri");
        k.Title(()=>kiriDelta.Checked?"资源压缩  ·  差分开启":"资源压缩  ·  独立存储");
        k.Choice("资源压缩格式",kiriFormat,"KiriFormat");
        k.Number("LZ4 HC 压缩级别",kiriLevel,"KiriLevel",3,12);
        k.Number("并发文件数",kiriWorkers,"KiriWorkers",1,8);
        k.Note("标准 LZ4 不使用压缩级别。LZ4 HC 级别越高，压缩通常越慢。");
        k.Note(()=>kiriDelta.Checked?"对标准 XP3 尝试图片差分并合并重复数据。":"关闭差分后资源独立存储，仍使用上方的 LZ4 设置。");
        k.Line();k.Title(()=>"引擎选项  ·  Kirikiri");
        k.Check(kiriPimg,"KiriPimg","压缩外置 PIMG 文件");
        k.Note("关闭后原样复制外置 PIMG，不影响包内资源。");
        k.Note("受保护 XP3 仍整包无损压缩，解包沿用蓝匣核心。");
        k.Media(kiriAudioEnabled,kiriVideoEnabled,"Kiri","标准 XP3 和外置文件");
        k.Note("固定有损转码：OGG Vorbis Q3、MP4 H.264、WebM VP9。");
        k.Note("导出保留转码版，原游戏不变。");

        var d=new Sheet(this,4,"Disk");
        d.Title(()=>"磁盘压缩  ·  所有引擎");d.Choice("NTFS 压缩",ntfs,"NtfsCompression");
        d.Note("开启：所有新压缩副本。自动：仅未匹配引擎的游戏。");
        d.Note("关闭：停用普通 NTFS 压缩。");d.Line();d.Title(()=>"静态资源");
        d.Check(optLzx,"StaticLzx","启用 LZX 静态资源压缩");
        d.Note("覆盖普通 NTFS 选项，仅压缩程序、资源包、影音等静态文件。");
        d.Note("跳过存档、配置、日志、缓存与未知类型，避免反复写入。");
        d.Note("仅用于 NTFS 卷的新压缩副本，不影响「原样加入」。");
        d.Note("右侧「磁盘压缩」可只处理影音和资源包，支持单独解除。");
        BuildMediaPages();
        foreach(int id in children)pages[id].RefreshRows();
    }
    void BuildMediaPages() {
        bool phone=editingProfile!=null && editingProfile.id=="lan";
        var a=new Sheet(this,8,"Audio");
        a.Title(()=>"RPG Maker  ·  MV / MZ",audioEnabled);
        a.Choice("编码器",audioCodec,"AudioCodec");
        a.Choice("音质  ·  可变码率",audioQuality,"AudioQuality",()=>audioCodec.SelectedIndex==0);
        a.Choice("目标码率  ·  双 / 单声道",opusRate,"OpusRate",()=>audioCodec.SelectedIndex==1);
        a.Note(()=>audioCodec.SelectedIndex==1?"Opus 仅用于已验证的 NW.js，带循环标记的音频保留原件。":"Vorbis Q 值越高，通常保留的细节越多，体积也越大。");
        a.Line();
        if(!phone)a.Title(()=>"Godot  ·  Opus 配音",godotAudioEnabled);
        customRate.Name="CustomRate";
        a.Number("自定义码率（kbps）",godotRate,"GodotOpusRate",24,128,()=>!phone,customRate);
        if(!phone){
            a.Note("默认 32 kbps。仅处理兼容的 48 kHz 非循环单声道配音。");
            a.Note("MP3 另行开启：4.7 转 Opus，4.6 保留 MP3（128/80 kbps）。");
        }
        a.Note(phone?"在 RPG Maker 页开启音频压缩。手机任务不共享 NW.js。":"在对应引擎页启用压缩。修改参数不会自动开启有损处理。");
        var v=new Sheet(this,9,"Video");
        v.Title(()=>"RPG Maker  ·  MV / MZ",videoEnabled);
        v.Choice("编码器",videoCodec,"VideoCodec");
        v.Number("Preset",av1Preset,"Av1Preset",4,12,()=>videoCodec.SelectedIndex==0);
        v.Choice("Preset",hevcPreset,"HevcPreset",()=>videoCodec.SelectedIndex==1);
        v.Number("CRF",av1Crf,"Av1Crf",0,63,()=>videoCodec.SelectedIndex==0);
        v.Number("CRF",hevcCrf,"HevcCrf",0,51,()=>videoCodec.SelectedIndex==1);
        v.Note(()=>videoCodec.SelectedIndex==1?"H.265 仅处理 MP4，需已通过播放验证的 NW.js。":"AV1 支持 WebM / MP4，保留原音轨，跳过透明视频。");
        v.Line();
        if(!phone)v.Title(()=>"Godot  ·  OGV",godotVideoEnabled);
        v.Choice("编码器",godotVideo,"GodotVideo",()=>!phone);
        customQuality.Name="CustomQuality";customPreset.Name="CustomPreset";customCrf.Name="CustomCrf";
        v.Number("自定义质量",godotTheoraQuality,"GodotTheoraQuality",0,10,()=>!phone && GodotVideoMode=="inter",customQuality);
        v.Number("自定义 Preset",godotAv1Preset,"GodotAv1Preset",4,12,()=>!phone && GodotVideoMode=="av1",customPreset);
        v.Number("自定义 CRF",godotAv1Crf,"GodotAv1Crf",0,63,()=>!phone && GodotVideoMode=="av1",customCrf);
        if(!phone)v.Note(()=>GodotVideoMode=="av1"?"AV1 支持无声或单条 Vorbis 音轨的 OGV，保留原音轨。":"帧间模式需独立 Theora 编码器，默认 Q6。");
        v.Note(phone?"在 RPG Maker 页开启视频压缩。不兼容的素材保留原片。":"在对应引擎页启用压缩。修改参数不会自动开启有损处理。");
    }
    void ThemeCompression() {
        foreach(int id in children){
            var sheet=pages[id];sheet.BackColor=sheet.Viewport.BackColor=ink.Paper;
            foreach(Control c in sheet.Controls){
                c.ForeColor=ink.Text;
                if(c is TileButton)((TileButton)c).Colors=ink;
                if(c is NumericUpDown)c.BackColor=ink.Field;
            }
            sheet.Invalidate(true);
        }
    }
    internal void ScrollRpg(int delta) {
        var sheet=pages[page];if(sheet==null)return;
        var viewport=sheet.Viewport;
        wheelRemainder-=delta*0.5;
        int dy=(int)wheelRemainder;wheelRemainder-=dy;
        int y=-viewport.AutoScrollPosition.Y,end=Math.Max(0,sheet.Height-viewport.ClientSize.Height);
        viewport.AutoScrollPosition=new Point(0,Math.Max(0,Math.Min(end,y+dy)));
    }
    public bool PreFilterMessage(ref Message m) {
        if(m.Msg!=0x020A || pages[page]==null || !Visible || ActiveForm!=this)return false;
        var c=Control.FromChildHandle(m.HWnd);
        if(c!=this && (c==null || !Contains(c)))return false;
        if(!new Rectangle(repack?22:182,22,530,ClientSize.Height-103).Contains(PointToClient(Cursor.Position)))return false;
        ScrollRpg(unchecked((short)(m.WParam.ToInt64() >> 16)));
        return true;
    }
}
