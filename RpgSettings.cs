using System;
using System.Drawing;
using System.Windows.Forms;

internal sealed partial class SettingsDialog {
    sealed class Sheet : Panel {
        internal Sheet() { DoubleBuffered=true; }
    }
    readonly Panel viewport=new Panel {Name="RpgScroll",AutoScroll=true,Visible=false};
    readonly Sheet sheet=new Sheet();
    readonly Font section=Ink.Type(15,true);
    double wheelRemainder;
    bool wheelRegistered;
    void BuildRpg() {
        viewport.SetBounds(199,86,505,374);
        sheet.SetBounds(0,0,484,619);
        viewport.Controls.Add(sheet);
        Controls.Add(viewport);
        sheet.Paint+=PaintRpg;
        Action<Control,int,int,int> put=(c,x,y,w)=>{
            c.SetBounds(x,y,w,c is NumericUpDown ? 24 : 39);
            sheet.Controls.Add(c);
        };
        put(imageFormat,263,42,216);
        put(method,364,98,103);
        put(webQuality,364,144,103);
        put(workers,364,190,103);
        put(shared,19,256,459);
        put(imageReencode,19,298,459);
        put(level,263,344,216);
        put(deltaMode,263,390,216);
        put(audioEnabled,19,519,210);
        put(videoEnabled,263,519,210);
        viewport.VerticalScroll.SmallChange=20;
    }
    void ThemeRpg() {
        sheet.BackColor=viewport.BackColor=ink.Paper;
        foreach(Control c in sheet.Controls) {
            c.ForeColor=ink.Text;
            if(c is TileButton)((TileButton)c).Colors=ink;
            if(c is NumericUpDown)c.BackColor=ink.Field;
        }
        sheet.Invalidate(true);
    }
    void PaintRpg(object sender,PaintEventArgs e) {
        if(ink==null)return;
        var g=e.Graphics;
        g.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
        Action<string,int> title=(s,y)=>Ink.Write(g,s,section,new Rectangle(19,y,460,34),ink.Violet);
        Action<string,int> row=(s,y)=>Ink.Write(g,s,Font,new Rectangle(19,y,230,39),ink.Text);
        Action<string,int> note=(s,y)=>Ink.Write(g,s,small,new Rectangle(19,y,460,25),ink.Muted);
        title(rpgDiffcut.Checked?"图片存储  ·  差分开启":"图片存储  ·  独立图片",0);
        row("图像格式",42);
        row("WebP 压缩级别  ·  0–6",88);
        row("图像质量  ·  0–100",134);
        row("图片处理线程数  ·  1–16",180);
        foreach(int y in new[]{88,134,180})Ink.Fill(g,ink.Field,new Rectangle(352,y,127,38),9);
        note(new[]{"无损 PNG 保留原像素，文件变小时才替换。","有损 PNG 减少 RGB 色阶，保留透明度。画质损失不可逆。",
            "无损 WebP 保留原像素，部分运行库显示半透明边缘时有取整差异。",
            "有损 WebP 仅用于背景、图片等目录。画质损失不可逆。",
            "自动选择优先使用无损 WebP，旧运行库或半透明像素有风险时用 PNG。"}[imageFormat.SelectedIndex],224);
        row("无损差分等级  ·  zlib",344);
        row("重编码方式",390);
        note("图像重编码已锁定，差分等级和重编码方式随之停用。",435);
        using(var pen=new Pen(ink.Line))g.DrawLine(pen,19,473,479,473);
        title("媒体压缩  ·  MV / MZ",481);
        note("音频和视频均为有损压缩。可在左侧对应页面调整编码参数。",565);
    }
    internal void ScrollRpg(int delta) {
        // Keep fractional touchpad movement. Consume the wheel even over a spinner.
        wheelRemainder-=delta*0.5;
        int dy=(int)wheelRemainder;
        wheelRemainder-=dy;
        var y=-viewport.AutoScrollPosition.Y;
        var end=Math.Max(0,sheet.Height-viewport.ClientSize.Height);
        viewport.AutoScrollPosition=new Point(0,Math.Max(0,Math.Min(end,y+dy)));
    }
    public bool PreFilterMessage(ref Message m) {
        if(m.Msg!=0x020A || page!=1 || !Visible || ActiveForm!=this)return false;
        var c=Control.FromChildHandle(m.HWnd);
        if(c!=this && (c==null || !Contains(c)))return false;
        if(!new Rectangle(182,22,530,ClientSize.Height-103).Contains(PointToClient(Cursor.Position)))return false;
        ScrollRpg(unchecked((short)(m.WParam.ToInt64() >> 16)));
        return true;
    }
}
