using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using System.Windows.Forms;

internal sealed class AgentTranscript : FlowLayoutPanel {
    readonly AgentWindow window;
    Ink colors;
    Bubble active;
    internal AgentTranscript(AgentWindow window,Ink colors) {
        this.window=window;this.colors=colors;
        AutoScroll=true;FlowDirection=FlowDirection.TopDown;WrapContents=false;
        Padding=new Padding(0,window.Px(5),0,window.Px(5));BackColor=colors.Paper;
    }
    internal bool Empty {get {return active==null;}}
    internal void Clear() {
        active=null;
        while(Controls.Count>0)Controls[Controls.Count-1].Dispose();
        AutoScrollPosition=Point.Empty;
    }
    internal void SetTheme(Ink ink) {
        colors=ink;BackColor=ink.Paper;
        foreach(Bubble row in Controls)row.SetTheme(ink);
    }
    internal void Begin(bool user) {
        bool follow=AtEnd();
        active=new Bubble(window,Math.Max(1,Width-SystemInformation.VerticalScrollBarWidth-2),user,colors,this);
        Controls.Add(active);
        if(follow)ScrollToEnd();
    }
    internal void Append(string text) {
        bool follow=AtEnd();
        for(int start=0;start<text.Length;) {
            if(active.Length>=6000)Begin(active.User);
            int count=Math.Min(6000-active.Length,text.Length-start);
            if(start+count<text.Length && Char.IsHighSurrogate(text[start+count-1]))count--;
            if(count==0){Begin(active.User);continue;}
            active.Append(text.Substring(start,count));start+=count;
        }
        if(follow)ScrollToEnd();
    }
    bool AtEnd() {return !VerticalScroll.Visible || VerticalScroll.Value+VerticalScroll.LargeChange>=VerticalScroll.Maximum-window.Px(12);}
    void ScrollToEnd() {
        PerformLayout();AutoScrollPosition=new Point(0,Math.Max(0,DisplayRectangle.Height-ClientSize.Height));
    }

    sealed class Bubble : Panel {
        readonly AgentWindow window;
        readonly BubbleText text;
        readonly int inset,maximum;
        Ink colors;
        Rectangle frame;
        internal readonly bool User;
        internal int Length {get {return text.TextLength;}}
        internal Bubble(AgentWindow window,int width,bool user,Ink colors,Control transcript) {
            this.window=window;this.colors=colors;User=user;
            Width=width;inset=window.Px(12);maximum=Math.Max(2*inset+1,(int)(width*.84));
            Margin=new Padding(window.Px(4),0,0,window.Px(9));
            DoubleBuffered=true;
            text=new BubbleText(transcript) {Font=window.Font,ReadOnly=true,WordWrap=true,DetectUrls=false,
                BorderStyle=BorderStyle.None,ScrollBars=RichTextBoxScrollBars.None,TabStop=false,
                AccessibleName=user?"我":"游戏库助手"};
            Controls.Add(text);
            SetTheme(colors);Arrange();
        }
        internal void SetTheme(Ink ink) {
            colors=ink;BackColor=ink.Paper;text.BackColor=User?ink.Tint:ink.Field;text.ForeColor=ink.Text;
            Invalidate();
        }
        internal void Append(string part) {
            int start=text.SelectionStart,length=text.SelectionLength;
            text.Select(text.TextLength,0);text.SelectedText=part;
            if(length>0)text.Select(start,length);
            Arrange();
        }
        void Arrange() {
            var flags=TextFormatFlags.WordBreak|TextFormatFlags.TextBoxControl|TextFormatFlags.NoPrefix;
            var measured=TextRenderer.MeasureText(text.Text.Length==0?" ":text.Text+" ",text.Font,new Size(maximum-2*inset,0),flags);
            int width=Math.Min(maximum,Math.Max(window.Px(64),measured.Width+2*inset));
            int left=User?Width-width-window.Px(2):window.Px(1);
            text.SetBounds(left+inset,1+inset,width-2*inset,text.Height);
            int height=Math.Max(measured.Height,text.RequestContentHeight())+window.Px(4);
            frame=new Rectangle(left,1,width,height+2*inset);
            text.Height=height;
            Height=frame.Bottom+1;
            Invalidate();
        }
        protected override void OnPaint(PaintEventArgs e) {
            base.OnPaint(e);
            e.Graphics.SmoothingMode=SmoothingMode.AntiAlias;
            Ink.Fill(e.Graphics,User?colors.Tint:colors.Field,frame,window.Px(13),colors.Line);
        }
    }
    sealed class BubbleText : RichTextBox {
        readonly Control transcript;
        int contentHeight;
        internal BubbleText(Control transcript) {
            this.transcript=transcript;
            ContentsResized+=(s,e)=>contentHeight=e.NewRectangle.Height;
        }
        internal int RequestContentHeight() {
            if(TextLength==0)return Font.Height;
            const int requestResize=0x0441;
            SendMessage(Handle,requestResize,IntPtr.Zero,IntPtr.Zero);
            return Math.Max(Font.Height,contentHeight);
        }
        [DllImport("user32.dll")] static extern IntPtr SendMessage(IntPtr window,int message,IntPtr wParam,IntPtr lParam);
        protected override void WndProc(ref Message m) {
            if(m.Msg==0x020A && transcript.IsHandleCreated) {
                m.Result=SendMessage(transcript.Handle,m.Msg,m.WParam,m.LParam);return;
            }
            base.WndProc(ref m);
        }
    }
}
