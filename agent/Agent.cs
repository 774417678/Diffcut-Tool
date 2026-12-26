using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal class AgentCommand {
    public string action {get;set;}
    public string text {get;set;}
    public string query {get;set;}
    public int offset {get;set;}
    public int[] ids {get;set;}
}

// The host uses pixel fonts. Scale text and the corresponding drawing coordinates together.
internal sealed class AgentWindow : Form {
    readonly float scale;
    internal readonly Font Small, Heading, Strong;
    readonly Font body;
    internal AgentWindow(Form anchor,string caption,int width,int height) {
        var area=Screen.FromControl(anchor).WorkingArea;
        using(var graphics=anchor.CreateGraphics()) {
            float fit=Math.Min((area.Width-24f)/width,(area.Height-56f)/height);
            scale=Math.Min(graphics.DpiX/96f,Math.Max(0.75f,fit));
        }
        AutoScaleMode=AutoScaleMode.None;
        Text=caption;
        ShowInTaskbar=false;
        ShowIcon=false;
        MaximizeBox=MinimizeBox=false;
        FormBorderStyle=FormBorderStyle.FixedSingle;
        DoubleBuffered=true;
        body=Ink.Type(Px(14));
        Font=body;
        Small=Ink.Type(Px(13));
        Heading=Ink.Type(Px(20),true);
        Strong=Ink.Type(Px(15),true);
        ClientSize=new Size(Px(width),Px(height));
    }
    internal int Px(int value) {return (int)Math.Round(value*scale);}
    internal Rectangle Box(int x,int y,int width,int height) {
        return Rectangle.FromLTRB(Px(x),Px(y),Px(x+width),Px(y+height));
    }
    internal T Put<T>(T child,int x,int y,int width,int height) where T:Control {
        child.Bounds=Box(x,y,width,height);
        Controls.Add(child);
        return child;
    }
    protected override void Dispose(bool disposing) {
        base.Dispose(disposing);
        if(!disposing)return;
        body.Dispose();Small.Dispose();Strong.Dispose();Heading.Dispose();
    }
}

internal sealed class AgentConfig : IDisposable {
    static readonly string[] efforts={"","none","low","medium","high"};
    readonly AgentWindow dialog;
    readonly Pick protocol,reasoning;
    readonly TextBox address,model,key,context;
    readonly Ink ink;
    internal AgentService Saved {get;private set;}

    internal AgentConfig(Form parent,Ink colors,AgentService service) {
        ink=colors;
        var current=service??new AgentService();
        dialog=new AgentWindow(parent,"游戏库助手  ·  API 配置",524,578) {
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent
        };
        protocol=dialog.Put(new Pick("OpenAI  ·  Chat Completions","Anthropic  ·  Messages") {
            AccessibleName="协议",SelectedIndex=current.Protocol=="Anthropic"?1:0
        },140,70,344,38);
        address=Field("API 地址",current.Address,118);
        model=Field("模型 ID",current.Model,188);
        key=Field("API Key",current.Key,236);
        key.UseSystemPasswordChar=true;
        reasoning=dialog.Put(new Pick("跟随模型默认值","关闭  ·  none","低  ·  low","中  ·  medium","高  ·  high") {
            AccessibleName="思考强度",SelectedIndex=Math.Max(0,Array.IndexOf(efforts,current.Reasoning))
        },140,356,344,38);
        context=Field("上下文",current.ContextTokens==0?"":current.ContextTokens.ToString(CultureInfo.InvariantCulture),404);
        context.Width-=dialog.Px(65);
        var cancel=dialog.Put(new TileButton("取消","quiet",null,()=>dialog.DialogResult=DialogResult.Cancel),288,518,92,42);
        var save=dialog.Put(new TileButton("保存","primary",null,Save),388,518,116,42);
        dialog.CancelButton=cancel;
        dialog.AcceptButton=save;
        dialog.Paint+=Paint;
        dialog.Shown+=(s,e)=>{ink.Apply(dialog);address.Focus();};
        ink.Apply(dialog);
    }
    internal void Show(Form parent) {dialog.ShowDialog(parent);}
    public void Dispose() {dialog.Dispose();}
    TextBox Field(string name,string value,int top) {
        var box=dialog.Put(new TextBox {AccessibleName=name,Text=value,Tag="input",BorderStyle=BorderStyle.None},154,top,316,38);
        box.Top+=(dialog.Px(38)-box.Height)/2;
        box.GotFocus+=(s,e)=>dialog.Invalidate();
        box.LostFocus+=(s,e)=>dialog.Invalidate();
        return box;
    }
    void DrawField(Graphics g,Control control,int top) {
        Ink.Write(g,control.AccessibleName,dialog.Font,dialog.Box(40,top,100,38),ink.Text);
        if(control is TextBox)
            Ink.Fill(g,ink.Field,dialog.Box(141,top+1,341,35),dialog.Px(9),control.Focused?ink.Violet:ink.Field);
    }
    void Paint(object sender,PaintEventArgs args) {
        var g=args.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Ink.Fill(g,ink.Paper,dialog.Box(20,18,484,276),dialog.Px(17),ink.Line);
        Ink.Fill(g,ink.Paper,dialog.Box(20,306,484,178),dialog.Px(17),ink.Line);
        Ink.Glyph(g,"settings",dialog.Px(49),dialog.Px(46),ink.Violet);
        Ink.Write(g,"连接服务",dialog.Strong,dialog.Box(68,30,160,32),ink.Text);
        DrawField(g,protocol,70);
        DrawField(g,address,118);
        Ink.Write(g,"支持根地址、/v1 或完整接口地址",dialog.Small,dialog.Box(143,156,341,24),ink.Muted);
        DrawField(g,model,188);
        DrawField(g,key,236);
        Ink.Glyph(g,"stack",dialog.Px(49),dialog.Px(333),ink.Violet);
        Ink.Write(g,"模型参数",dialog.Strong,dialog.Box(68,317,160,32),ink.Text);
        DrawField(g,reasoning,356);
        DrawField(g,context,404);
        Ink.Write(g,"tokens",dialog.Small,dialog.Box(425,404,55,38),ink.Muted);
        Ink.Write(g,"留空使用 128,000，范围 4,096–2,000,000",dialog.Small,dialog.Box(143,443,341,26),ink.Muted);
        Ink.Write(g,"密钥由 Windows 当前账户加密。",dialog.Small,dialog.Box(24,497,258,22),ink.Muted);
        Ink.Write(g,"发送内容包括对话、库统计及查询到的",dialog.Small,dialog.Box(24,518,266,21),ink.Muted);
        Ink.Write(g,"游戏名称和格式。",dialog.Small,dialog.Box(24,539,266,21),ink.Muted);
    }
    void Save() {
        int tokens=0;
        string value=context.Text.Trim();
        if(value.Length>0 && (!Int32.TryParse(value,NumberStyles.None,CultureInfo.InvariantCulture,out tokens) || tokens<4096 || tokens>2000000)) {
            MessageBox.Show(dialog,"上下文请留空，或填写 4,096 至 2,000,000 之间的整数。","检查上下文");
            context.Focus();context.SelectAll();
            return;
        }
        var next=new AgentService {
            Address=address.Text.Trim(),Key=key.Text.Trim(),Model=model.Text.Trim(),
            Protocol=protocol.SelectedIndex==1?"Anthropic":"OpenAI",
            Reasoning=efforts[reasoning.SelectedIndex],ContextTokens=tokens
        };
        try {
            next.Save();
            Saved=next;
            dialog.DialogResult=DialogResult.OK;
        } catch(Exception ex) {
            MessageBox.Show(dialog,ex is ArgumentException?ex.Message:"配置保存失败，请检查本机账户和目录权限。","游戏库助手");
        }
    }
}

public sealed class LibraryAgent : IDisposable {
    readonly Form owner;
    readonly Form head;
    readonly Func<string> state;
    readonly Func<string,string,Dictionary<int,string>,CancellationToken,Task<object>> tool;
    readonly List<object> history=new List<object>();
    readonly Dictionary<int,string> localIds=new Dictionary<int,string>();

    readonly List<TileButton> suggestions=new List<TileButton>();
    readonly CancellationTokenSource lifetime=new CancellationTokenSource();
    readonly Image portrait;
    CancellationTokenSource current;
    Ink colors;
    AgentService service;
    AgentWindow chat;
    AgentTranscript transcript;
    TextBox input;
    TileButton send,clear,settingsButton,addGame;
    Label status,cue;
    bool waiting;

    public LibraryAgent(Form parent,Form portrait,bool dark,Func<string> snapshot,
        Func<string,string,Dictionary<int,string>,CancellationToken,Task<object>> run) {
        owner=parent;head=portrait;colors=new Ink(dark);state=snapshot;tool=run;
        using(var stream=parent.GetType().Assembly.GetManifestResourceStream("AgentPortrait.png")) {
            if(stream!=null)using(var image=Image.FromStream(stream))this.portrait=new Bitmap(image);
            else if(head.BackgroundImage!=null)this.portrait=new Bitmap(head.BackgroundImage);
        }

    }
    public void Open(bool settings) {
        if(service==null) {
            try {service=AgentService.Load();} catch {MessageBox.Show(owner,"配置读取失败，请重新填写。");}
        }
        if(settings || service==null)Configure();
        if(!settings && !lifetime.IsCancellationRequested)OpenChat();
    }
    public void Dispose() {

        lifetime.Cancel();
        if(chat!=null && !chat.IsDisposed)chat.Dispose();
        if(portrait!=null)portrait.Dispose();
        lifetime.Dispose();
    }
    public void SetTheme(bool dark) {
        if(colors.Night==dark)return;
        colors=new Ink(dark);
        ApplyTheme();
    }
    void ApplyTheme() {
        if(chat==null)return;
        colors.Apply(chat);
        input.BackColor=status.BackColor=cue.BackColor=colors.Paper;
        transcript.SetTheme(colors);
        chat.Invalidate();
    }
    void PlaceChat() {
        var area=Screen.FromControl(head).WorkingArea;
        int gap=chat.Px(8);
        int left=head.Right+gap;
        if(left+chat.Width>area.Right)left=head.Left-chat.Width-gap;
        chat.Location=new Point(Math.Max(area.Left,Math.Min(area.Right-chat.Width,left)),
            Math.Max(area.Top,Math.Min(area.Bottom-chat.Height,head.Top)));
    }
    void Configure() {
        if(waiting){MessageBox.Show(owner,"请等当前回复结束后再配置。");return;}
        Form parent=chat!=null && chat.Visible?chat:owner;
        using(var config=new AgentConfig(parent,colors,service)) {
            config.Show(parent);
            if(config.Saved==null)return;
            service=config.Saved;
            NewChat();
        }
    }
    void NewChat() {
        history.Clear();
        localIds.Clear();
        if(chat==null)return;
        transcript.Clear();
        transcript.Hide();
        foreach(var button in suggestions)button.Show();
        chat.Invalidate();input.Focus();
    }
    void OpenChat() {
        if(chat==null) {
            chat=new AgentWindow(head,"Diffcut Tool  ·  游戏库助手",452,578) {StartPosition=FormStartPosition.Manual};
            settingsButton=chat.Put(new TileButton("配置","quiet","settings",Configure),240,10,88,38);
            clear=chat.Put(new TileButton("新对话","normal","plus",NewChat),330,10,106,38);
            transcript=chat.Put(new AgentTranscript(chat,colors) {Visible=false,AccessibleName="对话记录"},27,70,398,347);
            Suggest("按引擎统计游戏库","stack",234);
            Suggest("找出所有原版游戏","search",290);
            Suggest("查看处理队列","log",346);
            input=chat.Put(new TextBox {Multiline=true,BorderStyle=BorderStyle.None,MaxLength=4000,
                AccessibleName="输入问题",TabIndex=0},32,455,388,52);
            cue=chat.Put(new Label {Text="输入问题，或键入 /dctool help…",Tag="dim",Cursor=Cursors.IBeam,AutoSize=true},33,455,180,24);
            cue.BringToFront();
            cue.MouseDown+=(s,e)=>input.Focus();
            input.TextChanged+=(s,e)=>cue.Visible=input.TextLength==0;
            addGame=chat.Put(new TileButton("添加游戏","quiet","plus",AddGame),26,514,108,38);
            status=chat.Put(new Label {TextAlign=ContentAlignment.MiddleLeft,Tag="dim",Font=chat.Small},143,514,184,38);
            send=chat.Put(new TileButton("发送","primary",null,SendOrStop) {OnPaper=true},332,514,92,38);
            input.KeyDown+=(s,e)=>{if(e.KeyCode==Keys.Enter && !e.Shift){e.SuppressKeyPress=true;if(!waiting)Send();}};
            input.GotFocus+=(s,e)=>chat.Invalidate();
            input.LostFocus+=(s,e)=>chat.Invalidate();
            chat.FormClosing+=(s,e)=>{if(e.CloseReason==CloseReason.UserClosing){e.Cancel=true;chat.Hide();}};
            chat.Paint+=PaintChat;
            chat.Shown+=(s,e)=>ApplyTheme();
            SetBusy(false);
            ApplyTheme();
            PlaceChat();
        } else if(!Screen.FromControl(chat).WorkingArea.IntersectsWith(chat.Bounds))PlaceChat();
        if(!chat.Visible)chat.Show(owner);
        chat.Activate();input.Focus();
    }
    void Suggest(string text,string glyph,int top) {
        var button=new TileButton(text,"normal",glyph,()=>{input.Text=text;Send();}) {LeftAligned=true};
        suggestions.Add(chat.Put(button,24,top,404,46));
    }
    void PaintChat(object sender,PaintEventArgs args) {
        var g=args.Graphics;
        g.SmoothingMode=SmoothingMode.AntiAlias;
        Ink.Star(g,chat.Px(28),chat.Px(29),chat.Px(10),colors.Violet);
        Ink.Star(g,chat.Px(36),chat.Px(21),chat.Px(4),colors.Gold);
        Ink.Write(g,service==null?"游戏库助手":service.Model,chat.Strong,chat.Box(46,10,191,38),colors.Text);
        if(transcript.Empty)PaintWelcome(g);
        else Ink.Fill(g,colors.Paper,chat.Box(16,60,420,366),chat.Px(17),colors.Line);
        Ink.Fill(g,colors.Paper,chat.Box(16,440,420,122),chat.Px(17),input.Focused?colors.Violet:colors.Line);
    }
    void PaintWelcome(Graphics g) {
        var banner=chat.Box(24,72,404,138);
        using(var path=Ink.Box(banner,chat.Px(18)))
        using(var brush=new LinearGradientBrush(banner,colors.Sky,colors.Dusk,8f)) {
            g.FillPath(brush,path);
            var saved=g.Save();
            g.SetClip(path,CombineMode.Intersect);
            Ink.Star(g,chat.Px(295),chat.Px(104),chat.Px(7),colors.Gold);
            Ink.Star(g,chat.Px(282),chat.Px(121),chat.Px(4),colors.Violet);
            if(portrait!=null) {
                g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                g.DrawImage(portrait,chat.Box(297,78,121,153));
            }
            g.Restore(saved);
        }
        Ink.Write(g,"想整理哪些游戏？",chat.Heading,chat.Box(46,100,233,42),colors.Text);
        Ink.Write(g,"找游戏、看统计，或问我怎么用。",chat.Font,chat.Box(46,145,246,28),colors.Text);
    }
    void BeginMessage(bool user) {
        if(transcript.Empty) {
            foreach(var button in suggestions)button.Hide();
            transcript.Show();
        }
        transcript.Begin(user);
        chat.Invalidate();
    }
    void Append(string text) {transcript.Append(text);}
    void Write(bool user,string message) {BeginMessage(user);Append(message);}
    async void AddGame() {
        if(waiting)return;
        waiting=true;clear.Enabled=settingsButton.Enabled=addGame.Enabled=send.Enabled=false;
        status.Text="等待选择游戏…";
        try {
            object result=await tool("{\"action\":\"library_add\",\"mode\":\"copy\"}",null,new Dictionary<int,string>(),lifetime.Token);
            if(lifetime.IsCancellationRequested)return;
            var receipt=new JavaScriptSerializer().DeserializeObject(new JavaScriptSerializer().Serialize(result)) as Dictionary<string,object>;
            if(receipt==null)Write(false,Convert.ToString(result));
            else {
                int accepted=Convert.ToInt32(receipt["accepted"]);
                int completed=Convert.ToInt32(receipt["completed"]);
                bool busy=(bool)receipt["busy"];
                Write(false,busy?"已提交 "+accepted+" 个游戏入库。你可以在主窗口查看处理进度。":
                    completed==accepted?"已将 "+completed+" 个游戏加入游戏库。":
                    "已加入 "+completed+" 个游戏，另有 "+(accepted-completed)+" 个未完成。请查看主窗口的处理记录。");
            }
        } catch(OperationCanceledException) {}
          catch(Exception) {if(!lifetime.IsCancellationRequested)Write(false,"未能完成入库，请查看主窗口的处理记录。");}
        finally {if(!lifetime.IsCancellationRequested)SetBusy(false);}
    }
    void SetBusy(bool busy) {
        waiting=busy;
        clear.Enabled=settingsButton.Enabled=addGame.Enabled=!busy;
        send.Enabled=true;
        send.Text=busy?"停止":"发送";
        status.Text=busy?"正在等待回复…":"Enter 发送 · Shift+Enter 换行";
    }
    void SendOrStop() {
        if(!waiting){Send();return;}
        if(current==null)return;
        status.Text="正在停止…";
        send.Enabled=false;
        current.Cancel();
    }
    string LocalReceipt(JavaScriptSerializer json,object result) {
        var text=result as string;
        if(text!=null)return text;
        string serialized=json.Serialize(result);
        var map=json.DeserializeObject(serialized) as Dictionary<string,object>;
        object entries,usage;
        if(map!=null && map.TryGetValue("usage",out usage) && map.TryGetValue("commands",out entries)) {
            var lines=new List<string>{(string)usage,""};
            foreach(var row in (object[])entries) {
                var fields=(Dictionary<string,object>)row;
                lines.Add("/"+fields["command"]+" · "+fields["description"]);
            }
            return String.Join("\r\n",lines);
        }
        return serialized;
    }
    async void Send() {
        string question=input.Text.Trim();
        if(waiting || question=="")return;
        bool local=question=="/dctool" || question.StartsWith("/dctool ",StringComparison.Ordinal);
        if(!local && service==null) {Configure();if(service==null)return;}
        current=CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
        var token=current.Token;
        SetBusy(true);input.Clear();
        Write(true,question);
        try {
            var json=new JavaScriptSerializer();
            if(local) {
                status.Text="正在运行 DCTool 命令…";
                string line=question=="/dctool"?"dctool help":question.Substring(1);
                object result=await tool(json.Serialize(new {action="cli",command=line}),question,localIds,token);
                token.ThrowIfCancellationRequested();
                Write(false,LocalReceipt(json,result));
                return;
            }
            string prompt=AgentService.Prompt()+"\n当前状态："+state();
            var messages=new List<object>(history);
            var request=new {role="user",content=question};
            messages.Add(request);
            var ids=new Dictionary<int,string>();
            const int maxTools=12;
            for(int i=0;i<=maxTools;i++) {
                int before=messages.Count;
                bool streamed=false;
                string raw=(await service.Ask(prompt,messages,history.Count,token,part=>{
                    if(token.IsCancellationRequested || String.IsNullOrEmpty(part))return;
                    if(!streamed) {
                        BeginMessage(false);
                        status.Text="正在回复…";
                        streamed=true;
                    }
                    Append(part);
                })??"").Trim();
                token.ThrowIfCancellationRequested();
                int removed=before-messages.Count;
                if(removed>0)history.RemoveRange(0,removed);
                if(raw.StartsWith("```") && raw.Contains("\n"))raw=raw.Substring(raw.IndexOf('\n')+1).TrimEnd('`').Trim();
                AgentCommand command=null;
                if(raw.StartsWith("{")) {
                    try {command=json.Deserialize<AgentCommand>(raw);}
                    catch(ArgumentException){throw new IOException("服务返回了无效的操作格式，请重试。");}
                }
                if(command==null || command.action=="reply") {
                    string answer=command==null?raw:command.text;
                    if(String.IsNullOrWhiteSpace(answer))throw new IOException("服务没有返回回复内容。");
                    if(!streamed)Write(false,answer);
                    history.Add(request);history.Add(new {role="assistant",content=answer});
                    return;
                }
                if(i==maxTools)break;
                status.Text="正在处理游戏库操作…";
                object result=await tool(raw,question,ids,token);
                token.ThrowIfCancellationRequested();
                messages.Add(new {role="assistant",content=raw});
                messages.Add(new {role="user",content="本地工具结果："+json.Serialize(result)});
                status.Text="正在整理结果…";
            }
            Write(false,"已达到本轮操作上限，请缩小查询范围。");
        } catch(Exception ex) {
            if(!lifetime.IsCancellationRequested) {
                if(token.IsCancellationRequested)Write(false,"已停止回复。");
                else {
                    Write(false,ex is IOException?ex.Message:ex is OperationCanceledException?"服务响应超时。":"请求失败，请检查网络、服务地址和返回格式。");
                    if(input.Text=="")input.Text=question;
                }
            }
        } finally {
            current.Dispose();current=null;
            if(!lifetime.IsCancellationRequested){SetBusy(false);if(chat.Visible)input.Focus();}
        }
    }
}
