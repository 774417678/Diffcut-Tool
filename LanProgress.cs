using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO.MemoryMappedFiles;
using System.IO;
using System.Windows.Forms;
using System.Threading;

internal sealed class LanProgress : IDisposable {
    // A session-local, transient progress channel. No paths, binding information or game data.
    readonly MemoryMappedFile map;
    readonly MemoryMappedViewAccessor v;
    internal LanProgress(){
        map=MemoryMappedFile.CreateOrOpen(@"Local\DiffcutLanMeterV3",192);
        v=map.CreateViewAccessor();
    }
    internal void Publish(int step,long done=0,long total=0,long bps=0){
        Write(step==1?0:step>=7?2:1,step,done,total,bps);
    }
    internal void ClearStage(int i){Write(i,0,0,0,0);}
    void Write(int i,int step,long done,long total,long bps){
        int x=64*i;int seq=(v.ReadInt32(x)&~1)+1;
        v.Write(x,seq);Thread.MemoryBarrier();v.Write(x+4,step);v.Write(x+8,done);v.Write(x+16,total);v.Write(x+24,bps);
        v.Write(x+32,DateTime.UtcNow.Ticks);Thread.MemoryBarrier();v.Write(x,seq+1);
    }
    internal bool Read(out int step,out long done,out long total,out long bps){
        int start=(int)((DateTime.UtcNow.Ticks/TimeSpan.TicksPerSecond/3)%3);
        for(int j=0;j<3;j++){
            int x=64*((start+j)%3),seq=v.ReadInt32(x);Thread.MemoryBarrier();
            step=v.ReadInt32(x+4);done=v.ReadInt64(x+8);total=v.ReadInt64(x+16);bps=v.ReadInt64(x+24);
            long t=v.ReadInt64(x+32);Thread.MemoryBarrier();
            if((seq&1)==0&&seq==v.ReadInt32(x)&&step>=1&&step<=8&&DateTime.UtcNow.Ticks-t<TimeSpan.FromSeconds(12).Ticks)return true;
        }
        step=0;done=total=bps=0;return false;
    }
    internal void Job(string dir){
        int step;long done,total;
        try{
            using(var f=new FileStream(Path.Combine(dir,"meter"),FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete))
            using(var reader=new StreamReader(f)){
                var s=reader.ReadLine().Split(' ');
                if(s.Length==3 && int.TryParse(s[0],out step) && step>=2 && step<=6 &&
                    long.TryParse(s[1],out done) && long.TryParse(s[2],out total))Publish(step,done,total);
            }
        }catch(IOException){Publish(2);}
    }
    public void Dispose(){v.Dispose();map.Dispose();}
}

internal sealed class LanBubble : IDisposable {
    readonly Form owner;
    readonly Func<Ink> theme;
    readonly LanProgress data=new LanProgress();
    readonly AgentOverlay popup;
    readonly Bitmap avatar;
    readonly System.Windows.Forms.Timer timer=new System.Windows.Forms.Timer{Interval=250};
    readonly float scale;
    string last;
    int wave;
    static readonly string[] Steps={"","正在接收游戏","解包与校验","正在分析图片","差分裁剪","无损图片检查","打包裁剪结果","正在回传游戏","正在发送游戏"};
    internal LanBubble(Form host,Func<Ink> colors){
        owner=host;theme=colors;
        using(var g=host.CreateGraphics())scale=g.DpiX/96f;
        popup=new AgentOverlay(new Size((int)Math.Ceiling(370*scale),(int)Math.Ceiling(92*scale)),true);
        using(var s=typeof(LanBubble).Assembly.GetManifestResourceStream("AgentPortrait.png"))
        using(var img=Image.FromStream(s))avatar=new Bitmap(img);
        owner.LocationChanged+=Move;owner.SizeChanged+=Move;owner.VisibleChanged+=Move;
        timer.Tick+=Tick;timer.Start();
    }
    void Move(object sender,EventArgs e){
        if(owner.WindowState==FormWindowState.Minimized||!owner.Visible){popup.Hide();return;}
        popup.Location=owner.PointToScreen(new Point(owner.ClientSize.Width-popup.Width-12,owner.ClientSize.Height-popup.Height-12));
    }
    string localTitle,localStage;
    int localDone,localTotal;
    internal void StartLocal(string title,int index,int count){
        localTitle=title.Length>20?title.Substring(0,19)+"…":title;
        localStage="本机裁剪  "+index+" / "+count;localDone=localTotal=0;
    }
    internal void Observe(string text){
        if(localTitle==null || String.IsNullOrEmpty(text))return;
        var m=System.Text.RegularExpressions.Regex.Match(text,@"(图片分析与差分校验|图片检查|Godot · [^ ]+)\s+(\d+)\s*/\s*(\d+)");
        int done,total;
        if(m.Success && int.TryParse(m.Groups[2].Value,out done) && int.TryParse(m.Groups[3].Value,out total) && total>0 && done<=total){
            localStage=m.Groups[1].Value;localDone=done;localTotal=total;
        }else if(text.StartsWith("正在分析图片")||text.StartsWith("候选配对")||text.StartsWith("独立图片")){
            localStage=text.StartsWith("正在")?"正在分析图片":text.StartsWith("候选")?"正在编码差分":"正在写入游戏库";
            localDone=localTotal=0;
        }
    }
    internal void StopLocal(){localTitle=null;}
    void Tick(object sender,EventArgs e){
        int step;long n,total,rate;
        bool remote=data.Read(out step,out n,out total,out rate);
        if(!owner.Visible||owner.WindowState==FormWindowState.Minimized||(!remote && localTitle==null)){
            if(popup.Visible)popup.Hide();last=null;return;
        }
        Ink ink=theme();
        string title=remote?(step==8?"设备传输":"局域网裁剪")+"   ·   "+Steps[step]:localStage;
        string detail=total==0?"正在处理，请稍候…":step==1||step>=7?
            String.Format("{0:F1} / {1:F1} MB    {2:F0} Mbps",n/1e6,total/1e6,rate*8e-6):
            String.Format("{0:N0} / {1:N0} 项",n,total);
        if(!remote){n=localDone;total=localTotal;detail=total>0?String.Format("{0:N0} / {1:N0} 项",n,total):localTitle;}
        int pct=total>0?(int)Math.Min(100,n*100/total):-1;
        string key=title+detail+pct+ink.Night;
        if(last!=key || pct<0){
            popup.SetFrame(Render(ink,title,detail,pct));last=key;
        }
        if(!popup.Visible){Move(null,null);popup.Show(owner);}
    }
    internal Bitmap Render(Ink ink,string title,string detail,int pct){
        var frame=new Bitmap(popup.Width,popup.Height,PixelFormat.Format32bppPArgb);
        using(var g=Graphics.FromImage(frame))
        using(var font=new Font("Microsoft YaHei UI",14,FontStyle.Bold,GraphicsUnit.Pixel))
        using(var small=new Font("Microsoft YaHei UI",12,GraphicsUnit.Pixel))
        using(var fg=new SolidBrush(ink.Text))
        using(var violet=new SolidBrush(ink.Violet))
        using(var dim=new SolidBrush(ink.Muted))
        using(var paper=new SolidBrush(ink.Paper)){
            g.ScaleTransform(scale,scale);g.SmoothingMode=SmoothingMode.AntiAlias;
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;
            g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            Ink.Fill(g,Color.FromArgb(42,0,0,0),new Rectangle(3,6,282,83),17);
            Ink.Fill(g,ink.Paper,new Rectangle(2,2,282,83),17,ink.Line);
            g.FillPolygon(paper,new Point[]{new Point(280,40),new Point(296,52),new Point(280,56)});
            g.DrawString(title,font,fg,15,11);
            if(pct>=0)g.DrawString(pct+"%",font,violet,230,11);
            g.DrawString(detail,small,dim,16,37);
            Ink.Fill(g,ink.Tint,new Rectangle(17,64,250,6),3);
            if(pct!=0)Ink.Fill(g,ink.Violet,new Rectangle(pct<0?17+Math.Abs(((wave++*14)%400)-200):17,64,pct<0?50:Math.Max(6,pct*250/100),6),3);
            float zoom=Math.Min(74f/avatar.Width,80f/avatar.Height);
            g.DrawImage(avatar,331-avatar.Width*zoom/2,46-avatar.Height*zoom/2,avatar.Width*zoom,avatar.Height*zoom);
        }
        return frame;
    }
    public void Dispose(){
        timer.Stop();timer.Dispose();owner.LocationChanged-=Move;owner.SizeChanged-=Move;owner.VisibleChanged-=Move;
        popup.Dispose();avatar.Dispose();data.Dispose();
    }
}
