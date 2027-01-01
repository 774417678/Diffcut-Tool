using System;
using System.IO;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

public partial class Library {
    AgentIcon assistant;
    AgentQueueTask[] agentBatch=new AgentQueueTask[0];
    void SyncAgent() {
        if(storage.agent && assistant==null)
            assistant=new AgentIcon(this,ink,AgentState,RunAgentTool,DisableAgent);
        if(!storage.agent && assistant!=null) {assistant.Dispose();assistant=null;}
    }
    void DisableAgent() {
        storage.agent=false;
        try {storage.Save();}
        catch(Exception ex){storage.agent=true;Error(ex.Message);return;}
        SyncAgent();
    }
    string AgentState() {return new JavaScriptSerializer().Serialize(AgentStateData());}
    object AgentStateData() {
        return new {
            version=UpdateCheck.Current.ToString(), total=games.Count, visible=list.Items.Count,
            selected=list.SelectedItems.Count, queued=queue.Count, busy, launching,
            storage.theme,storage.share,storage.imageFormat,storage.imageReencode,storage.webp,storage.audioEnabled,storage.videoEnabled,storage.videoCodec,storage.ntfs,storage.unityDiff,storage.rpgDiffcut,storage.godotDiffcut,storage.kiriDelta,storage.kiriAudioEnabled,storage.kiriVideoEnabled,
            storage.deltaWorkers,storage.deltaDirect,storage.deltaReuse,storage.webpCompensation,storage.rgssDelta,storage.level,storage.workers,storage.webpMethod,
            storage.webpQuality,storage.audioCodec,storage.audioQuality,storage.opusRate,storage.av1Preset,storage.av1Crf,storage.hevcPreset,storage.hevcCrf,storage.unity,storage.withBundles,storage.quality,storage.threads
        };
    }
    Task<object> RunAgentTool(string raw,string userMessage,Dictionary<int,string> ids,CancellationToken token) {
        AgentCommand command;
        try {
            command=new JavaScriptSerializer().Deserialize<AgentCommand>(raw);
            if(command!=null && command.action=="cli")command=AgentCli.Parse(command.command);
        } catch(FormatException ex){return Task.FromResult<object>(ex.Message);}
        if(command!=null && !String.IsNullOrWhiteSpace(command.path) && !MentionsAgentPath(userMessage,command.path))
            return Task.FromResult<object>("路径需由用户在当前消息中明确给出。省略 --path 可打开本地选择器。");
        return AgentTool(command,ids,token);
    }
    static bool MentionsAgentPath(string message,string path) {
        if(String.IsNullOrEmpty(message))return false;
        for(int position=0;;) {
            int index=message.IndexOf(path,position,StringComparison.OrdinalIgnoreCase);
            if(index<0)return false;
            int end=index+path.Length;
            if((index==0 || (message[index-1]>127 || !AgentPathContinuation(message[index-1]))) &&
               (end==message.Length || !AgentPathContinuation(message[end])))return true;
            position=index+1;
        }
    }
    static bool AgentPathContinuation(char value) {
        return value=='\\' || value=='/' || value=='.' || value=='_' || value=='-' || Char.IsLetterOrDigit(value);
    }
    async Task<object> AgentTool(AgentCommand cmd,Dictionary<int,string> ids,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if(cmd==null)return "未知操作";
        string q=(cmd.query??"").Trim();
        if(q.Length>200 || q.Any(Char.IsControl))return "关键词过长或含控制字符";
        switch(cmd.action) {
            case "help":return AgentCli.Help();
            case "state":return AgentStateData();
            case "diagnose":return new {state=AgentStateData(),libraryExists=Directory.Exists(GameFolder),
                runtimeExists=Directory.Exists(RuntimeFolder),engineExists=Directory.Exists(Path.Combine(Base,"engine")),
                rpgExists=Directory.Exists(Path.Combine(Base,"rpg")),last=agentBatch};
            case "inspect":
                if(cmd.ids==null || cmd.ids.Length==0 || cmd.ids.Length>40 || cmd.ids.Any(id=>!ids.ContainsKey(id)))
                    return "请先查询游戏库并指定有效 ID";
                var entries=games.ToDictionary(g=>g.exe,Paths);
                if(cmd.ids.Any(id=>!entries.ContainsKey(ids[id])))return "目标已变化，请重新查询游戏库";
                return cmd.ids.Distinct().Select(id=>{
                    var game=entries[ids[id]];
                    return new {id,name=game.DisplayName,game.engine,format=game.DisplayKind,game.OriginalBytes,
                        game.PackedBytes,game.Ratio,game.Shared,game.NtfsEnabled,entryExists=File.Exists(game.exe)};
                }).ToArray();
            case "queue": return AgentQueue(cmd.offset,ids);
            case "queue_status": return new {busy,cancelling=running!=null && running.IsCancellationRequested,last=agentBatch};
            case "stats":
                return games.GroupBy(g=>new {g.engine,g.DisplayKind}).Select(group=>new {type=group.Key,count=group.Count()}).ToArray();
            case "find":case "selected":
                var rows=cmd.action=="selected"?SelectedGames():games.Where(g=>
                    (g.DisplayName+" "+g.engine+" "+g.DisplayKind).IndexOf(q,StringComparison.OrdinalIgnoreCase)>=0).ToArray();
                return new {total=rows.Length,items=rows.Skip(Math.Max(0,cmd.offset)).Take(40).Select(g=>{
                    int id=ids.Count+1;
                    ids.Add(id,g.exe);
                    return new {id,name=g.DisplayName,g.engine,format=g.DisplayKind,g.OriginalBytes,g.PackedBytes,g.Ratio};
                }).ToArray()};
            case "refresh":
                int version=++scanVersion;
                string root=GameFolder;
                var fresh=await Task.Run(()=>ScanLibrary(root),token);
                token.ThrowIfCancellationRequested();
                if(version!=scanVersion || fresh==null)return "刷新失败或游戏库已变化";
                ApplyScan(fresh);
                return AgentStateData();
            case "search":
                search.Text=q;
                return new {visible=list.Items.Count,query=search.Text};
            case "queue_plan":case "queue_run":case "queue_import":case "queue_interrupt":case "queue_remove":case "library_add":
            case "compress":case "repack":case "restore":case "reveal":case "shortcut":case "translation":case "release_ntfs":case "launch":
            case "settings":case "select":case "rename":case "icon":case "export":case "delete":
                break;
            default:return "未知操作";
        }
        if(cmd.action=="queue_plan")return AgentQueuePlan(cmd,ids);
        if(cmd.action=="queue_interrupt") {
            if(!Enabled || running==null || running.IsCancellationRequested)return "目前没有可中断的任务";
            var operation=running;
            if(!ConfirmAgent("中断当前处理？已完成的游戏保留。"))return "用户未确认";
            if(operation!=running || operation.IsCancellationRequested)return "原任务已结束或正在停止";
            Interrupt();return "已请求中断，等待清理";
        }
        if(busy || launching!=0 || !Enabled)return "主窗口忙，请稍后再试";
        if(cmd.action=="queue_run" || cmd.action=="queue_remove" || cmd.action=="library_add" && cmd.ids!=null && cmd.ids.Length>0) {
            var queued=AgentQueueTargets(cmd,ids);
            if(queued==null)return "请先用 queue 获取本轮队列 ID";
            if(cmd.action=="queue_remove") {
                if(!ConfirmAgent("从待处理队列移除 "+queued.Length+" 项？\r\n\r\n"+AgentQueueNames(queued)))return "用户取消移除";
                foreach(var game in queued){queue.Remove(game);jobs.Items.Remove(game);}
                ShowSelection();
                return new {removed=queued.Length,total=queue.Count};
            }
            return await BeginAgentQueue(queued,cmd.action=="library_add" && String.IsNullOrEmpty(cmd.mode)?"copy":cmd.mode,token);
        }
        if(cmd.action=="queue_import" || cmd.action=="library_add")return await AgentImport(cmd,ids,token);
        if(cmd.action=="settings") {ChooseSettings();return "设置窗口已关闭";}
        if(cmd.ids==null || cmd.ids.Length==0 || cmd.ids.Length>40 || cmd.ids.Any(id=>!ids.ContainsKey(id)))return "需要本轮查询的有效 ID";
        var targets=new HashSet<string>(cmd.ids.Select(id=>ids[id]),Paths);
        if(games.Count(g=>targets.Contains(g.exe))!=targets.Count)return "目标已变化，请重新查询";
        if(cmd.action!="select" && cmd.action!="export" && cmd.action!="delete" && targets.Count!=1)return "仅支持单选";
        search.Clear();
        changingSelection=true;
        try {
            list.ClearSelected();
            for(int i=0;i<list.Items.Count;i++)
                if(targets.Contains(((Game)list.Items[i]).exe))list.SetSelected(i,true);
        } finally {changingSelection=false;ShowSelection();}
        if(list.SelectedIndices.Count!=targets.Count)return "选择未完成";
        list.TopIndex=list.SelectedIndices[0];
        switch(cmd.action) {
            case "select":return "已选中 "+targets.Count+" 项";
            case "rename":renameGame.PerformClick();break;
            case "icon":editArt.PerformClick();break;
            case "export":ExportGame();break;
            case "delete":DeleteGames();break;
            case "reveal":
                folder.PerformClick();return "已请求打开游戏目录";
            case "shortcut":
                if(!shortcut.Enabled || !ConfirmAgent("为《"+((Game)list.SelectedItem).DisplayName+"》生成快捷方式？"))return "未生成快捷方式";
                shortcut.PerformClick();return "已请求生成快捷方式，请查看主窗口结果";
            case "translation":
                if(!translation.Visible || !translation.Enabled)return "当前游戏没有加载翻译入口";
                translation.PerformClick();return "已打开本地译表管理流程";
            case "release_ntfs":
                if(!diskButton.Visible || !diskButton.Enabled)return "当前游戏不可操作";
                ConfirmDisk(list.SelectedItem as Game,false,true);return "已打开解除 NTFS 压缩流程";
            case "launch":
                if(!play.Enabled || !ConfirmAgent("启动游戏《"+((Game)list.SelectedItem).DisplayName+"》？"))return "未启动游戏";
                play.PerformClick();return "已请求启动游戏，请查看主窗口结果";
            case "compress":
                if(!enableCompression.Visible || !enableCompression.Enabled)return "当前游戏没有启用压缩入口";
                enableCompression.PerformClick();return "已打开原生启用压缩流程；若已确认，使用 queue_status 查询繁忙状态";
            case "repack":
                if(!repack.Visible || !repack.Enabled)return "当前游戏没有重打包入口";
                repack.PerformClick();return "已打开原生重打包流程；若已确认，使用 queue_status 查询繁忙状态";
            case "restore":
                if(!restore.Visible || !restore.Enabled)return "当前游戏没有恢复共享运行组件入口";
                restore.PerformClick();return "已打开原生恢复流程；若已确认，使用 queue_status 查询繁忙状态";
        }
        return "已请求原生界面处理，结果需查看游戏库";
    }
    sealed class AgentQueueTask {
        public string name {get;set;}
        public string mode {get;set;}
        public string status {get;set;}
    }
    object AgentQueue(int offset,Dictionary<int,string> ids) {
        return new {total=queue.Count,items=queue.Skip(Math.Max(0,offset)).Take(40).Select(game=>AgentQueueRow(game,ids)).ToArray()};
    }
    object AgentQueueRow(Game game,Dictionary<int,string> ids) {
        int id=ids.Count+1;ids.Add(id,game.exe);
        return new {id,name=game.DisplayName,game.engine,format=game.DisplayKind,canProcess=CanProcess(game),selected=jobs.SelectedItem==game};
    }
    Game[] AgentQueueTargets(AgentCommand cmd,Dictionary<int,string> ids) {
        if(cmd.ids==null || cmd.ids.Length==0 || cmd.ids.Length>40 || cmd.ids.Any(id=>!ids.ContainsKey(id)))return null;
        var requested=new HashSet<string>(cmd.ids.Select(id=>ids[id]),Paths);
        var found=queue.Where(game=>requested.Contains(game.exe)).ToArray();
        return found.Length==requested.Count?found:null;
    }
    bool AgentQueueAvailable(Game game,string mode) {
        if(mode=="copy")return true;
        if(mode=="preview")return !unityDiff.Checked && game.engine=="Unity" && PlanFor(game).Engine;
        return mode=="compress" && CanProcess(game);
    }
    object AgentQueuePlan(AgentCommand cmd,Dictionary<int,string> ids) {
        var targets=AgentQueueTargets(cmd,ids);
        if(targets==null)return "请先用 queue 获取本轮队列 ID，再指定要处理的条目";
        if(cmd.mode!="copy" && cmd.mode!="preview" && cmd.mode!="compress")return "请选择 compress、copy 或 preview";
        if(busy)return "当前批次处理中，完成后再预览新批次";
        var batch=new Batch(this,CancellationToken.None,cmd.mode=="copy");
        return new {mode=cmd.mode,items=targets.Select(g=>new {name=g.DisplayName,g.engine,format=g.DisplayKind,
            available=AgentQueueAvailable(g,cmd.mode),engineCompression=batch.PlanFor(g).Engine,
            lzx=batch.PlanFor(g).Lzx && (batch.PlanFor(g).Engine || !ContainsPath(GameFolder,g.Root)),
            ntfs=batch.PlanFor(g).Ntfs && (batch.PlanFor(g).Engine || !ContainsPath(GameFolder,g.Root)),
            unityCrunch=g.engine=="Unity" && g.kind=="原版" && batch.PlanFor(g).Engine && !batch.UnityDiff && batch.Codec>1,
            alreadyInLibrary=ContainsPath(GameFolder,g.Root)}).ToArray(),
            options=new {batch.RpgDiffcut,batch.GodotDiffcut,GodotVideo=batch.Media.Video,GodotAudio=batch.Media.Audio,GodotOpusRate=batch.Media.Rate,GodotQuality=batch.Media.Quality,GodotPreset=batch.Media.Preset,GodotCrf=batch.Media.Crf,batch.KiriDelta,batch.KiriAudio,batch.KiriVideo,batch.UnityLabel,batch.UnityDiff,batch.WithBundles,batch.Threads,batch.Quality,batch.Level,batch.ImageFormat,batch.ImageReencode,batch.WebP,batch.WebPQuality,batch.Audio,batch.Video,batch.VideoPreset,batch.VideoCrf,batch.Shared,batch.RgssDelta,batch.Ntfs}};
    }
    Form AgentDialogOwner() {
        var active=Form.ActiveForm;
        return active!=null && active.Owner==this?active:this;
    }
    bool ConfirmAgent(string message) {
        return MessageBox.Show(AgentDialogOwner(),message,"游戏库助手",MessageBoxButtons.OKCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.OK;
    }
    string[] PickAgentSources() {
        var parent=AgentDialogOwner();
        using(var dialog=new Form {Text="添加游戏",Font=Font,FormBorderStyle=FormBorderStyle.FixedDialog,
            StartPosition=FormStartPosition.CenterParent,ClientSize=new Size(370,132),ShowInTaskbar=false,MaximizeBox=false,MinimizeBox=false}) {
            var hint=new Label {Text="选择游戏文件夹，或直接指定游戏的启动程序。",Left=20,Top=17,Width=330,Height=34};
            var folderButton=new TileButton("选择文件夹","primary","folder",()=>dialog.DialogResult=DialogResult.Yes);
            var fileButton=new TileButton("选择 EXE","normal",null,()=>dialog.DialogResult=DialogResult.No);
            var cancel=new TileButton("取消","quiet",null,()=>dialog.DialogResult=DialogResult.Cancel);
            folderButton.SetBounds(20,66,138,44);fileButton.SetBounds(166,66,104,44);cancel.SetBounds(278,66,72,44);
            dialog.Controls.AddRange(new Control[]{hint,folderButton,fileButton,cancel});
            dialog.CancelButton=cancel;ink.Apply(dialog);
            var choice=dialog.ShowDialog(parent);
            if(choice==DialogResult.Yes) {
                using(var picker=new FolderBrowserDialog {Description="选择游戏根目录",ShowNewFolderButton=false})
                    return picker.ShowDialog(parent)==DialogResult.OK?new[]{picker.SelectedPath}:null;
            }
            if(choice==DialogResult.No) {
                using(var picker=new OpenFileDialog {Title="选择游戏启动程序",Filter="游戏启动程序 (*.exe)|*.exe",Multiselect=true,CheckFileExists=true})
                    return picker.ShowDialog(parent)==DialogResult.OK?picker.FileNames:null;
            }
            return null;
        }
    }
    string ValidateAgentSource(string path) {
        if(String.IsNullOrWhiteSpace(path) || path.Length<4 || !Char.IsLetter(path[0]) || path[1]!=':' || path[2]!='\\' && path[2]!='/')
            throw new IOException("请选择本地游戏文件夹或 EXE。");
        string full=Path.GetFullPath(path);
        if(ContainsPath(full,GameFolder) || ContainsPath(full,RuntimeFolder) || ContainsPath(RuntimeFolder,full) ||
           ContainsPath(full,Base) || ContainsPath(Path.Combine(Base,"engine"),full) || ContainsPath(Path.Combine(Base,"rpg"),full))
            throw new IOException("请选择具体游戏，不能选择工具目录、盘符根目录或运行库。");
        for(var dir=new DirectoryInfo(full);dir!=null;dir=dir.Parent) {
            if(dir.Exists && (Linked(dir.FullName) || dir.Name.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase)))
                throw new IOException("请选择实际游戏目录，不能使用链接或暂存目录。");
        }
        return full;
    }
    async Task<object> AgentImport(AgentCommand cmd,Dictionary<int,string> ids,CancellationToken token) {
        bool add=cmd.action=="library_add";
        string mode=String.IsNullOrEmpty(cmd.mode)?"copy":cmd.mode;
        if(add && mode!="copy" && mode!="compress")return "添加游戏支持原样入库或压缩入库";
        string[] sources;
        if(String.IsNullOrWhiteSpace(cmd.path))sources=PickAgentSources();
        else sources=new[]{cmd.path};
        if(sources==null || sources.Length==0)return "用户取消选择游戏";
        try {
            var full=sources.Select(ValidateAgentSource).Distinct(Paths).ToArray();
            var entries=await Task.Run(()=>full.SelectMany(FindEntries).Distinct(Paths).Take(41).ToArray(),token);
            token.ThrowIfCancellationRequested();
            if(busy || launching!=0 || !Enabled)return "主窗口忙，请稍后再试";
            if(entries.Length>40)return "发现超过 40 个入口，请选择更具体的游戏目录或 EXE";
            if(entries.Length==0)return "没有发现游戏入口，请改选游戏 EXE";
            var targets=new List<Game>();
            int existing=0,skipped=0;
            int before=queue.Count;
            foreach(string entry in entries) {
                try {
                    if(Paths.Equals(Path.GetFileName(entry),Game.Marker)) {
                        if(InsideLibrary(Path.GetDirectoryName(entry)))existing++;
                        else skipped++;
                        continue;
                    }
                    if(add && mode=="copy" && InsideLibrary(Path.GetDirectoryName(entry)) && File.Exists(entry) && !Linked(entry)) {existing++;continue;}
                    var game=AddEntry(entry,null);
                    if(game==null)existing++;else targets.Add(game);
                } catch(IOException ex) {skipped++;Append("Agent 添加游戏："+ex.Message);}
                  catch(UnauthorizedAccessException) {skipped++;}
            }
            if(existing>0)RefreshLibrary();
            if(add && targets.Count>0)return await BeginAgentQueue(targets.ToArray(),mode,token);
            if(add && existing>0 && skipped==0)return "所选游戏已在当前游戏库中";
            if(add)return "没有可入库的入口。请选择普通游戏 EXE；共享运行库的副本请先用原生导出功能生成独立版本。";
            return new {added=queue.Count-before,total=queue.Count,alreadyInLibrary=existing,skipped,items=targets.Select(game=>AgentQueueRow(game,ids)).ToArray()};
        } catch(OperationCanceledException) {throw;}
          catch(IOException ex) {Append("Agent 添加游戏："+ex.Message);return "无法读取所选游戏，请检查路径、目录权限和主窗口记录";}
          catch(UnauthorizedAccessException) {return "没有读取所选游戏的权限";}
          catch(ArgumentException) {return "游戏路径格式无效，请用本地选择器重新选择";}
    }
    static string AgentQueueNames(Game[] targets) {
        string names=String.Join("\r\n",targets.Take(12).Select(g=>"• "+g.DisplayName+"  ("+g.Root+")"));
        return names+(targets.Length>12?"\r\n其余 "+(targets.Length-12)+" 项请先到队列核对。":"");
    }
    async Task<object> BeginAgentQueue(Game[] targets,string mode,CancellationToken token) {
        if(targets.Any(game=>!AgentQueueAvailable(game,mode)))return "部分游戏无法按指定模式处理，请检查队列选项";
        bool raw=mode=="copy",dry=mode=="preview";
        string title=raw?"原样入库":dry?"预估 Unity 体积":"压缩并入库";
        string message=title+" · "+targets.Length+" 项\r\n\r\n"+AgentQueueNames(targets);
        if(!raw && !dry && targets.Any(g=>g.engine=="Unity" && g.kind=="原版" && PlanFor(g).Engine) &&
           !unityDiff.Checked && codec.SelectedIndex>1)message+="\r\n\r\nCrunch 会有损重编码 Unity 纹理。";
        if(!raw && !dry && targets.Any(g=>(g.engine=="MV" || g.engine=="MZ") && PlanFor(g).Engine))
            message+="\r\n\r\n"+DistributionWarning+"\r\n"+RpgCompressionWarning();
        if(!ConfirmAgent(message))return "未开始入库，已选游戏保留在待处理队列";
        token.ThrowIfCancellationRequested();
        if(targets.Any(game=>!queue.Contains(game) || !AgentQueueAvailable(game,mode)) || busy || launching!=0)
            return "队列或处理选项已变化，请重新预览";
        var current=targets.ToDictionary(g=>g,g=>new AgentQueueTask {name=g.DisplayName,mode=mode,status="pending"});
        var batch=targets.Select(g=>current[g]).ToArray();
        agentBatch=batch;
        var processing=RunAgentQueue(targets,raw,dry,current);
        await Task.WhenAny(processing,Task.Delay(1800,token));
        return new {accepted=targets.Length,completed=batch.Count(g=>g.status=="completed" || g.status=="already_in_library"),busy=!processing.IsCompleted,last=batch};
    }
    async Task RunAgentQueue(Game[] targets,bool raw,bool dry,Dictionary<Game,AgentQueueTask> current) {
        try {await ProcessPending(targets,raw,dry,(game,status)=>current[game].status=status);}
        catch(Exception ex) {Append("Agent 队列："+ex.Message);}
        finally {
            foreach(var item in current.Values)
                if(item.status=="pending" || item.status=="running")item.status="unprocessed";
        }
    }
}

internal class AgentCommand {
    public string action {get;set;}
    public string text {get;set;}
    public string command {get;set;}
    public string query {get;set;}
    public string mode {get;set;}
    public string path {get;set;}
    public int offset {get;set;}
    public int[] ids {get;set;}
}

internal sealed class AgentOverlay : Form {
    Bitmap frame;
    readonly bool passThrough;
    internal AgentOverlay(Size size,bool transparent=false) {
        passThrough=transparent;
        FormBorderStyle=FormBorderStyle.None;ShowInTaskbar=false;StartPosition=FormStartPosition.Manual;
        AutoScaleMode=AutoScaleMode.None;ClientSize=size;Cursor=Cursors.Hand;
    }
    protected override bool ShowWithoutActivation {get {return true;}}
    protected override CreateParams CreateParams {
        get {var p=base.CreateParams;p.ExStyle|=0x80000|0x8000000|(passThrough?0x20:0);return p;}
    }
    internal void SetFrame(Bitmap image) {
        if(frame!=null)frame.Dispose();
        frame=image;
        if(IsHandleCreated)RenderFrame();
    }
    protected override void OnHandleCreated(EventArgs e) {base.OnHandleCreated(e);if(frame!=null)RenderFrame();}
    protected override void Dispose(bool disposing) {
        if(disposing && frame!=null){frame.Dispose();frame=null;}
        base.Dispose(disposing);
    }
    void RenderFrame() {
        Size size=frame.Size;
        var header=new BitmapHeader {Length=40,Width=size.Width,Height=-size.Height,Planes=1,Bits=32};
        IntPtr dc=CreateCompatibleDC(IntPtr.Zero),pixels;
        IntPtr bitmap=CreateDIBSection(dc,ref header,0,out pixels,IntPtr.Zero,0);
        try {
            if(dc==IntPtr.Zero || bitmap==IntPtr.Zero)return;
            // Windows expects premultiplied alpha in a top-down 32-bit DIB.
            var data=frame.LockBits(new Rectangle(Point.Empty,size),ImageLockMode.ReadOnly,PixelFormat.Format32bppPArgb);
            try {
                var row=new byte[size.Width*4];
                for(int y=0;y<size.Height;y++) {
                    Marshal.Copy(IntPtr.Add(data.Scan0,y*data.Stride),row,0,row.Length);
                    Marshal.Copy(row,0,IntPtr.Add(pixels,y*row.Length),row.Length);
                }
            } finally {frame.UnlockBits(data);}
            IntPtr previous=SelectObject(dc,bitmap);
            try {
                Point source=Point.Empty;
                var blend=new Blend {Opacity=255,Alpha=1};
                UpdateLayeredWindow(Handle,IntPtr.Zero,IntPtr.Zero,ref size,dc,ref source,0,ref blend,2);
            } finally {SelectObject(dc,previous);}
        } finally {
            if(bitmap!=IntPtr.Zero)DeleteObject(bitmap);
            if(dc!=IntPtr.Zero)DeleteDC(dc);
        }
    }
    [StructLayout(LayoutKind.Sequential)]
    struct BitmapHeader {
        public uint Length;
        public int Width,Height;
        public ushort Planes,Bits;
        public uint Compression,ImageSize;
        public int XResolution,YResolution;
        public uint Colors,ImportantColors;
    }
    [StructLayout(LayoutKind.Sequential,Pack=1)]
    struct Blend {public byte Operation,Flags,Opacity,Alpha;}
    [DllImport("gdi32.dll")] static extern IntPtr CreateCompatibleDC(IntPtr dc);
    [DllImport("gdi32.dll")] static extern IntPtr CreateDIBSection(IntPtr dc,ref BitmapHeader header,uint usage,out IntPtr pixels,IntPtr section,uint offset);
    [DllImport("gdi32.dll")] static extern IntPtr SelectObject(IntPtr dc,IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteObject(IntPtr item);
    [DllImport("gdi32.dll")] static extern bool DeleteDC(IntPtr dc);
    [DllImport("user32.dll")] static extern bool UpdateLayeredWindow(IntPtr hwnd,IntPtr destDc,IntPtr dest,ref Size size,IntPtr srcDc,ref Point source,int key,ref Blend blend,int flags);
}

internal sealed class AgentIcon : IDisposable {
    static readonly string settingsDir=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Diffcut Tool");
    static readonly string positionFile=Path.Combine(settingsDir,"agent-position.txt");
    static readonly string introFile=Path.Combine(settingsDir,"agent-intro-seen");
    readonly Form owner;
    readonly AgentOverlay head,bubble;
    readonly ContextMenuStrip menu=new ContextMenuStrip();
    readonly Func<string> state;
    readonly Func<string,string,Dictionary<int,string>,CancellationToken,Task<object>> run;
    readonly CancellationTokenSource lifetime=new CancellationTokenSource();
    readonly float scale;
    IDisposable component;
    Point? pinned;
    Point press,pressOrigin;
    bool pressing,dragging,loading,night,intro,disposed;
    public AgentIcon(Form parent,Ink ink,Func<string> snapshot,
        Func<string,string,Dictionary<int,string>,CancellationToken,Task<object>> execute,Action disable) {
        owner=parent;state=snapshot;run=execute;
        using(var g=parent.CreateGraphics())scale=g.DpiX/96f;
        head=new AgentOverlay(new Size(Px(84),Px(84)));
        bubble=new AgentOverlay(new Size(Px(174),Px(39)));
        var portrait=new Bitmap(head.Width,head.Height,PixelFormat.Format32bppPArgb);
        using(var stream=GetType().Assembly.GetManifestResourceStream("AgentPortrait.png"))
        using(var img=Image.FromStream(stream))
        using(var g=Graphics.FromImage(portrait)) {
            g.InterpolationMode=InterpolationMode.HighQualityBicubic;g.PixelOffsetMode=PixelOffsetMode.Half;
            float zoom=Math.Min((float)portrait.Width/img.Width,(float)portrait.Height/img.Height);
            float w=img.Width*zoom,h=img.Height*zoom;
            g.DrawImage(img,(portrait.Width-w)/2,(portrait.Height-h)/2,w,h);
        }
        head.SetFrame(portrait);
        pinned=LoadPosition();intro=!File.Exists(introFile) && !File.Exists(Path.Combine(settingsDir,"agent.dat"));
        menu.Items.Add("配置 API…",null,(s,e)=>Open(true));
        var reset=menu.Items.Add("恢复头像位置",null,(s,e)=>{pinned=null;SavePosition();Dock(s,e);});
        menu.Items.Add("关闭 agent",null,(s,e)=>disable());menu.Opening+=(s,e)=>reset.Enabled=pinned.HasValue;
        head.ContextMenuStrip=menu;
        head.MouseDown+=Press;head.MouseMove+=Drag;head.MouseUp+=Release;
        head.MouseCaptureChanged+=(s,e)=>{if(!head.Capture){pressing=false;if(!loading)head.Cursor=Cursors.Hand;}};
        bubble.MouseClick+=(s,e)=>{if(e.Button==MouseButtons.Left)Open(false);};
        owner.LocationChanged+=Dock;owner.SizeChanged+=Dock;owner.VisibleChanged+=Dock;owner.FormClosed+=Closed;
        Theme(ink);Dock(null,EventArgs.Empty);
    }
    int Px(int pixels) {return Math.Max(1,(int)Math.Round(pixels*scale));}
    static Point? LoadPosition() {
        try {
            if(!File.Exists(positionFile))return null;
            string[] fields=File.ReadAllText(positionFile).Split(',');
            int x,y;
            if(fields.Length==2 && Int32.TryParse(fields[0],out x) && Int32.TryParse(fields[1],out y) &&
               SystemInformation.VirtualScreen.Contains(x,y))return new Point(x,y);
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
        return null;
    }
    void SavePosition() {
        try {
            if(pinned.HasValue) {
                Directory.CreateDirectory(settingsDir);File.WriteAllText(positionFile,pinned.Value.X+","+pinned.Value.Y);
            } else File.Delete(positionFile);
        } catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
    void Press(object sender,MouseEventArgs e) {
        if(e.Button!=MouseButtons.Left || loading)return;
        pressing=true;dragging=false;press=Cursor.Position;pressOrigin=head.Location;head.Capture=true;
    }
    void Drag(object sender,MouseEventArgs e) {
        if(!pressing)return;
        var mouse=Cursor.Position;var threshold=SystemInformation.DragSize;
        int dx=mouse.X-press.X,dy=mouse.Y-press.Y;
        if(!dragging && Math.Abs(dx)<Math.Max(4,threshold.Width/2) && Math.Abs(dy)<Math.Max(4,threshold.Height/2))return;
        dragging=true;head.Cursor=Cursors.SizeAll;
        pinned=Clamp(new Point(pressOrigin.X+dx,pressOrigin.Y+dy),head.Size,Screen.FromPoint(mouse).WorkingArea);
        head.Location=pinned.Value;PlaceBubble();
    }
    void Release(object sender,MouseEventArgs e) {
        if(e.Button!=MouseButtons.Left || !pressing)return;
        pressing=false;head.Capture=false;head.Cursor=Cursors.Hand;
        if(dragging)SavePosition();else Open(false);
    }
    void Closed(object sender,EventArgs args){Dispose();}
    public void Dispose() {
        if(disposed)return;
        disposed=true;
        owner.LocationChanged-=Dock;owner.SizeChanged-=Dock;owner.VisibleChanged-=Dock;owner.FormClosed-=Closed;
        lifetime.Cancel();if(component!=null)component.Dispose();
        head.ContextMenuStrip=null;menu.Dispose();bubble.Dispose();head.Dispose();lifetime.Dispose();
    }
    public void Theme(Ink ink) {
        night=ink.Night;menu.BackColor=ink.Paper;menu.ForeColor=ink.Text;
        if(intro) {
            var image=new Bitmap(bubble.Width,bubble.Height,PixelFormat.Format32bppPArgb);
            using(var g=Graphics.FromImage(image))
            using(var font=new Font("Microsoft YaHei UI",Px(13),GraphicsUnit.Pixel))
            using(var brush=new SolidBrush(ink.Text))
            using(var format=new StringFormat {Alignment=StringAlignment.Center,LineAlignment=StringAlignment.Center}) {
                g.SmoothingMode=SmoothingMode.AntiAlias;g.TextRenderingHint=System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
                Ink.Fill(g,Color.FromArgb(52,Color.Black),new Rectangle(Px(2),Px(3),image.Width-Px(4),image.Height-Px(4)),Px(11));
                Ink.Fill(g,ink.Paper,new Rectangle(Px(2),Px(1),image.Width-Px(4),image.Height-Px(4)),Px(11),ink.Line);
                g.DrawString("有什么使用问题可以问我",font,brush,new RectangleF(0,0,image.Width,image.Height-Px(2)),format);
            }
            bubble.SetFrame(image);
        }
        if(component!=null)component.GetType().GetMethod("SetTheme").Invoke(component,new object[]{night});
    }
    static Point Clamp(Point p,Size size,Rectangle area) {
        return new Point(Math.Max(area.Left,Math.Min(area.Right-size.Width,p.X)),Math.Max(area.Top,Math.Min(area.Bottom-size.Height,p.Y)));
    }
    void Dock(object sender,EventArgs args) {
        if(!owner.Visible || owner.WindowState==FormWindowState.Minimized) {bubble.Hide();head.Hide();return;}
        var loc=pinned??new Point(owner.Right+Px(6),owner.Top+Px(90));
        var area=(pinned.HasValue?Screen.FromPoint(loc):Screen.FromControl(owner)).WorkingArea;
        head.Location=Clamp(loc,head.Size,area);
        if(!head.Visible)head.Show(owner);
        PlaceBubble();
    }
    void PlaceBubble() {
        if(!intro || !head.Visible){bubble.Hide();return;}
        Rectangle area=Screen.FromControl(head).WorkingArea;
        int x=head.Right+Px(4),y=head.Top+(head.Height-bubble.Height)/2;
        if(x+bubble.Width>area.Right)x=head.Left-bubble.Width-Px(4);
        if(x<area.Left) {x=head.Left+(head.Width-bubble.Width)/2;y=head.Bottom+Px(3);if(y+bubble.Height>area.Bottom)y=head.Top-bubble.Height-Px(3);}
        bubble.Location=Clamp(new Point(x,y),bubble.Size,area);
        if(!bubble.Visible)bubble.Show(owner);
    }
    void DismissIntro() {
        if(!intro)return;
        intro=false;bubble.Hide();
        try {Directory.CreateDirectory(settingsDir);File.WriteAllText(introFile,"");}
        catch(IOException) {} catch(UnauthorizedAccessException) {}
    }
    async void Open(bool settings) {
        if(loading || !owner.Enabled)return;
        loading=true;
        var token=lifetime.Token;
        try {
            if(component==null) {
                head.Cursor=Cursors.WaitCursor;
                byte[] data=await ComponentBytes(token);
                token.ThrowIfCancellationRequested();
                var type=System.Reflection.Assembly.Load(data).GetType("LibraryAgent",true);
                component=(IDisposable)Activator.CreateInstance(type,owner,head,night,state,run);
            }
            DismissIntro();
            component.GetType().GetMethod("Open").Invoke(component,new object[]{settings});
        } catch(Exception ex) {
            if(!token.IsCancellationRequested)
                MessageBox.Show(owner,"无法加载 agent 组件。"+Environment.NewLine+ex.GetBaseException().Message+
                    Environment.NewLine+"请检查网络，或将配套的 Diffcut.Agent.dll 放在主程序旁后重试。","Diffcut Tool");
        } finally {
            loading=false;
            if(!token.IsCancellationRequested)head.Cursor=Cursors.Hand;
        }
    }
    static bool Matches(byte[] bytes,string digest) {
        using(var hash=System.Security.Cryptography.SHA256.Create())
            return BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","")==digest;
    }
    static async Task<byte[]> ComponentBytes(CancellationToken token) {
        string digest;
        using(var file=typeof(AgentIcon).Assembly.GetManifestResourceStream("Agent.sha256"))
        using(var reader=new StreamReader(file))digest=reader.ReadToEnd().Trim();
        string cache=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Diffcut Tool","components",digest,"Diffcut.Agent.dll");
        foreach(string path in new[]{Path.Combine(Library.Base,"Diffcut.Agent.dll"),cache}) {
            if(!File.Exists(path) || new FileInfo(path).Length>2097152)continue;
            var local=File.ReadAllBytes(path);
            if(Matches(local,digest))return local;
        }
        string url="https://github.com/"+UpdateCheck.Repo+"/releases/download/v"+UpdateCheck.Current+"/Diffcut.Agent.dll";
        using(var client=new System.Net.Http.HttpClient(new System.Net.Http.HttpClientHandler {
            UseCookies=false,SslProtocols=System.Security.Authentication.SslProtocols.Tls12})) {
            client.Timeout=TimeSpan.FromSeconds(45);
            client.MaxResponseContentBufferSize=2097152;
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Diffcut-Tool/"+UpdateCheck.Current);
            using(var response=await client.GetAsync(url,token).ConfigureAwait(false)){
                if(!response.IsSuccessStatusCode)throw new IOException("下载失败，HTTP "+(int)response.StatusCode);
                byte[] data=await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                if(!Matches(data,digest))throw new IOException("组件与当前版本不匹配。");
                token.ThrowIfCancellationRequested();
                Directory.CreateDirectory(Path.GetDirectoryName(cache));
                string temp=cache+"."+Guid.NewGuid().ToString("N");
                try {
                    File.WriteAllBytes(temp,data);
                    if(File.Exists(cache))File.Replace(temp,cache,null);else File.Move(temp,cache);
                } finally {if(File.Exists(temp))File.Delete(temp);}
                return data;
            }
        }
    }
}
