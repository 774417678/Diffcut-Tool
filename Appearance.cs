using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using Microsoft.Win32;

internal sealed class Ink {
    public readonly bool Night;
    public readonly Color Page, Paper, Field, Line, Text, Muted, Violet, Tint, Primary, OnPrimary, Sky, Dusk, Gold;
    static Color Hex(string code) { return ColorTranslator.FromHtml("#"+code); }
    public Ink(bool night) {
        Night=night;
        Page=Hex(night?"191724":"F4F2FA"); Paper=Hex(night?"252232":"FFFFFF");
        Field=Hex(night?"302C40":"F5F3FA"); Line=Hex(night?"3D374F":"E5E0F0");
        Text=Hex(night?"F5F0FF":"30293F"); Muted=Hex(night?"BAB2CD":"706780");
        Violet=Hex(night?"C8AEFF":"7050A7"); Tint=Hex(night?"44385D":"EBE4FA");
        Primary=Hex(night?"C3A6FC":"7651B4"); OnPrimary=Hex(night?"291940":"FFFFFF");
        Sky=Hex(night?"302941":"F0EAFB"); Dusk=Hex(night?"655181":"CFBDEB"); Gold=Hex(night?"FFDB9A":"B8813E");
    }
    internal static bool Dark(string mode) {
        if (mode!="system") return mode=="dark";
        try { return 0.Equals(Registry.GetValue(@"HKEY_CURRENT_USER\Software\Microsoft\Windows\CurrentVersion\Themes\Personalize","AppsUseLightTheme",1)); }
        catch (Exception) { return false; }
    }
    [DllImport("dwmapi.dll")] static extern int DwmSetWindowAttribute(IntPtr hwnd,int key,ref int value,int length);
    public void Apply(Form form) {
        form.BackColor=Page; form.ForeColor=Text;
        foreach (Control child in form.Controls) {
            var button=child as TileButton;
            if (button!=null) { button.Colors=this; button.Invalidate(); continue; }
            string role=child.Tag as string;
            child.ForeColor=role=="dim" ? Muted : role=="accent" ? Violet : Text;
            if (child is TextBox || child is ListBox || child is NumericUpDown)
                child.BackColor=role=="input" ? Field : Paper;
        }
        if (form.IsHandleCreated) {
            int flag=Night ? 1 : 0;
            try { if (DwmSetWindowAttribute(form.Handle,20,ref flag,4)!=0) DwmSetWindowAttribute(form.Handle,19,ref flag,4); }
            catch (DllNotFoundException) { }
        }
        form.Invalidate(true);
    }
    internal static GraphicsPath Box(Rectangle r,int radius) {
        var path=new GraphicsPath(); int d=radius*2;
        path.AddArc(r.Left,r.Top,d,d,180,90); path.AddArc(r.Right-d,r.Top,d,d,270,90);
        path.AddArc(r.Right-d,r.Bottom-d,d,d,0,90); path.AddArc(r.Left,r.Bottom-d,d,d,90,90);
        path.CloseFigure(); return path;
    }
    internal static void Fill(Graphics g,Color color,Rectangle r,int radius,Color? border=null) {
        using (var path=Box(r,radius)) using (var brush=new SolidBrush(color)) {
            g.FillPath(brush,path);
            if (border.HasValue) using (var pen=new Pen(border.Value)) g.DrawPath(pen,path);
        }
    }
    internal static void Star(Graphics g,int x,int y,int s,Color c) {
        float k=s*.26f;
        using (var b=new SolidBrush(c)) g.FillPolygon(b,new[]{new PointF(x,y-s),new PointF(x+k,y-k),new PointF(x+s,y),new PointF(x+k,y+k),new PointF(x,y+s),new PointF(x-k,y+k),new PointF(x-s,y),new PointF(x-k,y-k)});
    }
    internal static void Glyph(Graphics g,string key,float x,float y,Color c) {
        if (String.IsNullOrEmpty(key)) return;
        var state=g.Save(); g.TranslateTransform(x,y); g.SmoothingMode=SmoothingMode.AntiAlias;
        using (var p=new Pen(c,1.65f) { StartCap=LineCap.Round,EndCap=LineCap.Round,LineJoin=LineJoin.Round })
        using (var b=new SolidBrush(c)) {
            switch (key) {
                case "plus": g.DrawLine(p,-6,0,6,0); g.DrawLine(p,0,-6,0,6); break;
                case "folder": g.DrawPolygon(p,new[]{new Point(-8,-6),new Point(-2,-6),new Point(0,-4),new Point(8,-4),new Point(8,6),new Point(-8,6)});g.DrawLine(p,-8,-1,8,-1); break;
                case "search": g.DrawEllipse(p,-7,-7,10,10);g.DrawLine(p,2,2,7,7);break;
                case "play": g.FillPolygon(b,new[]{new Point(-4,-7),new Point(7,0),new Point(-4,7)});break;
                case "right": g.DrawLines(p,new[]{new Point(-2,-4),new Point(2,0),new Point(-2,4)});break;
                case "down": g.DrawLines(p,new[]{new Point(-4,-2),new Point(0,2),new Point(4,-2)});break;
                case "settings":
                    for (int n=0;n<3;n++) { int h=n*5-5,a=n==1?3:-3;g.DrawLine(p,-7,h,a-2,h);g.DrawLine(p,a+2,h,7,h);g.DrawEllipse(p,a-2,h-2,4,4); }break;
                case "book": for (int n=0;n<3;n++) g.DrawLine(p,n*5-6,-6,n*5-6+(n==2?3:0),6); break;
                case "stack": g.DrawPolygon(p,new[]{new Point(-8,-3),new Point(0,-7),new Point(8,-3),new Point(0,1)});for(int n=1;n<=4;n+=3)g.DrawLines(p,new[]{new Point(-7,n),new Point(0,n+3),new Point(7,n)});break;
                case "bell":
                    g.DrawArc(p,-5,-7,10,10,180,180);
                    g.DrawLines(p,new[]{new Point(-5,-2),new Point(-5,1),new Point(-7,4),new Point(7,4),new Point(5,1),new Point(5,-2)});
                    g.DrawArc(p,-2,4,4,4,20,140);break;
                case "log":g.DrawLines(p,new[]{new Point(-6,-5),new Point(-1,0),new Point(-6,5)});g.DrawLine(p,1,5,7,5);break;
                case "moon":g.DrawArc(p,-7,-7,14,14,5,260);g.DrawArc(p,-1,-11,12,12,106,94);break;
                case "sun":g.DrawEllipse(p,-4,-4,8,8);for(int k=0;k<8;k++){g.DrawLine(p,0,-6,0,-8);g.RotateTransform(45);}break;
                case "drop":g.DrawLines(p,new[]{new Point(-7,3),new Point(-7,7),new Point(7,7),new Point(7,3)});g.DrawLine(p,0,-8,0,2);g.DrawLines(p,new[]{new Point(-4,-2),new Point(0,2),new Point(4,-2)});break;
            }
        }
        g.Restore(state);
    }
    internal static Font Type(int px,bool bold=false) { return new Font("Microsoft YaHei UI",px,bold?FontStyle.Bold:FontStyle.Regular,GraphicsUnit.Pixel); }
    internal static void Write(Graphics g,string text,Font font,Rectangle r,Color c,bool center=false) {
        TextRenderer.DrawText(g,text,font,r,c,TextFormatFlags.VerticalCenter|TextFormatFlags.SingleLine|TextFormatFlags.NoPrefix|TextFormatFlags.EndEllipsis|TextFormatFlags.NoPadding| (center?TextFormatFlags.HorizontalCenter:TextFormatFlags.Left));
    }
}

internal class TileButton : Button {
    public Ink Colors;
    public string StyleKey, Glyph;
    public bool OnPaper, LeftAligned;
    public bool OnBanner;
    bool hover,pressed;
    internal TileButton(string label,string style,string icon,Action action) {
        Text=label;StyleKey=style;Glyph=icon;FlatStyle=FlatStyle.Flat; FlatAppearance.BorderSize=0;
        BackColor=Color.Transparent;Cursor=Cursors.Hand;DoubleBuffered=true; UseVisualStyleBackColor=false;
        Click+=(s,e)=>action();
    }
    protected override void OnMouseEnter(EventArgs e){hover=true;Invalidate();base.OnMouseEnter(e);}
    protected override void OnMouseLeave(EventArgs e){hover=pressed=false;Invalidate();base.OnMouseLeave(e);}
    protected override void OnMouseDown(MouseEventArgs e){pressed=true;Invalidate();base.OnMouseDown(e);}
    protected override void OnMouseUp(MouseEventArgs e){pressed=false;Invalidate();base.OnMouseUp(e);}
    protected override void OnPaintBackground(PaintEventArgs e) {
        if (Colors==null)return;
        if (OnBanner) {
            using(var brush=new LinearGradientBrush(new Rectangle(356-Left,78-Top,700,208),Colors.Sky,Colors.Dusk,8f))
                e.Graphics.FillRectangle(brush,ClientRectangle);
        } else e.Graphics.Clear(OnPaper ? Colors.Paper : Colors.Page);
    }
    protected override void OnPaint(PaintEventArgs e) {
        Ink t=Colors;if(t==null)return;
        var g=e.Graphics;
        OnPaintBackground(e);
        g.SmoothingMode=SmoothingMode.AntiAlias;
        bool primary=StyleKey=="primary",active=StyleKey=="active",quiet=StyleKey=="quiet",choice=StyleKey=="choice";
        Color bg=primary?t.Primary:active?t.Tint:quiet?Color.Transparent:choice?t.Field:t.Paper;
        Color fg=primary?t.OnPrimary:active?t.Violet:t.Text;
        if (!Enabled){bg=t.Field;fg=Color.FromArgb(t.Muted.R,t.Muted.G,t.Muted.B);}
        var rect=new Rectangle(1,1,Width-3,Height-3);
        Ink.Fill(g,bg,rect,10,(!primary && !active && !quiet && !choice && Enabled)?t.Line:Color.Transparent);
        if (Enabled && (hover||pressed)) Ink.Fill(g,Color.FromArgb(pressed?48:25,primary?t.OnPrimary:t.Violet),rect,10);
        if (Focused && ShowFocusCues) Ink.Fill(g,Color.Transparent,rect,10,primary?t.OnPrimary:t.Violet);
        int shift=pressed?1:0;
        if(choice){Ink.Write(g,Text,Font,new Rectangle(13,shift,Width-39,Height),fg); Ink.Glyph(g,"down",Width-18,Height/2,t.Muted);}
        else if(LeftAligned) {
            const int inset=14;
            int right=String.IsNullOrEmpty(Glyph)?inset:32;
            Ink.Write(g,Text,Font,new Rectangle(inset,shift,Math.Max(0,Width-inset-right),Height),fg);
            Ink.Glyph(g,Glyph,Width-16,Height/2+shift,fg);
        }
        else {
            int icon=String.IsNullOrEmpty(Glyph)?0:24;
            int tw=Math.Min(Width-10-icon,TextRenderer.MeasureText(Text,Font,Size.Empty,TextFormatFlags.NoPadding).Width);
            int start=(Width-tw-icon)/2;
            Ink.Glyph(g,Glyph,start+8,Height/2+shift,fg);
            Ink.Write(g,Text,Font,new Rectangle(start+icon,shift,tw+2,Height),fg,true);
        }
    }
}

internal sealed class Pick : TileButton {
    readonly string[] entries;
    int index;
    internal Action Changed;
    internal Action<int,int> UserChanged;
    internal void SetLosslessOnly(bool enabled) {
        for(int i=2;i<menu.Items.Count;i++)menu.Items[i].Enabled=!enabled;
        if(enabled && index>=2)SelectedIndex=index%2;
    }
    internal int SelectedIndex {
        get { return index; }
        set { index=value;Text=entries[index];if(Changed!=null)Changed(); }
    }
    // WinForms still uses the drop-down handle after Closed. Keep one menu per
    // picker and release it only when its owning control is disposed.
    readonly ContextMenuStrip menu = new ContextMenuStrip { ShowImageMargin=false, ShowCheckMargin=true };
    internal Pick(params string[] values):base(values[0],"choice",null,delegate{}) {
        entries=values;OnPaper=true;
        for(int i=0;i<entries.Length;i++) {
            int n=i;
            var item=new ToolStripMenuItem(entries[i]) { AutoSize=false,Height=32 };
            item.Click+=(s,e)=>{
                int previous=index;
                SelectedIndex=n;
                if(previous!=index && UserChanged!=null)UserChanged(previous,index);
            };
            item.MouseEnter+=(s,e)=>item.ForeColor=Color.FromArgb(48,41,63);
            item.MouseLeave+=(s,e)=>item.ForeColor=menu.ForeColor;
            menu.Items.Add(item);
        }
        Click+=(s,e)=>{
            menu.Font=Font;menu.BackColor=Colors.Paper;menu.ForeColor=Colors.Text;
            for(int i=0;i<menu.Items.Count;i++) {
                var item=(ToolStripMenuItem)menu.Items[i];
                item.Checked=i==index;item.Width=Width;item.ForeColor=Colors.Text;
            }
            menu.Show(this,0,Height);
        };
    }
    protected override void Dispose(bool disposing) {
        if(disposing)menu.Dispose();
        base.Dispose(disposing);
    }
}
internal static class Presets {
    internal static Action<IWin32Window,string> WarnUnity=(owner,message)=>
        MessageBox.Show(owner,message,"Unity 打包提示",MessageBoxButtons.OK,MessageBoxIcon.Information);
    internal static void UnityWarnings(Form owner,Pick codec,CheckBox diff) {
        // Only direct input, never loading settings, page resets or codec normalization.
        codec.UserChanged=(previous,next)=>{
            if(previous%2==0 && next%2==1)
                WarnUnity(owner,"LZMA 会明显增加游戏加载时的解压开销，可能延长启动时间或导致切换场景时卡顿。建议使用 LZ4HC。");
        };
        diff.Click+=(s,e)=>{
            if(diff.Checked)
                WarnUnity(owner,"图片差分裁剪的效果因游戏而异，部分游戏的体积不会明显减小。打包可能更耗时，运行时还需要还原图片。");
        };
    }
    public static readonly int[] Levels={1,3,6,9};
    public static readonly string[] Rpg={"快速 · 1","标准 · 3","均衡 · 6","高压缩 · 9"};
    public static readonly string[] Unity={"LZ4HC","LZMA","LZ4HC + Crunch（有损）","LZMA + Crunch（有损）"};
}
