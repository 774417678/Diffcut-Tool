using System;
using System.IO;
using System.Drawing;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class Library {
    double? measuredRatio;
    string diskStatus="";
    FileSystemWatcher sizeWatch;
    int sizeDirty;
    DateTime nextMeasure;
    void StopMeasure(){
        if(measuring!=null)measuring.Cancel();
        if(sizeWatch!=null){sizeWatch.Dispose();sizeWatch=null;}
        sizeGame=null;
    }
    void ObserveSize(){
        list.MouseClick+=(s,e)=>{
            if(e.Button==MouseButtons.Left && list.SelectedIndices.Count==1 && list.IndexFromPoint(e.Location)==list.SelectedIndex && measuring==null)
                ShowGameSize(list.SelectedItem as Game,true);
        };
        Activated+=(s,e)=>{if(sizeGame!=null)Interlocked.Exchange(ref sizeDirty,1);};
        refresh.Tick+=(s,e)=>{
            if(sizeGame==null || busy || launching!=0 || measuring!=null || DateTime.UtcNow<nextMeasure)return;
            if(Interlocked.Exchange(ref sizeDirty,0)!=0)ShowGameSize(sizeGame,true);
        };

    }
    void OnSizeChange(object sender,FileSystemEventArgs e){
        Interlocked.Exchange(ref sizeDirty,1);
    }
    void WatchSize(string path){
        try{
            sizeWatch=new FileSystemWatcher(path){
                IncludeSubdirectories=true,NotifyFilter=NotifyFilters.FileName|NotifyFilters.DirectoryName|NotifyFilters.Size|
                NotifyFilters.LastWrite|NotifyFilters.Attributes
            };
            sizeWatch.Created+=OnSizeChange;sizeWatch.Changed+=OnSizeChange;sizeWatch.Deleted+=OnSizeChange;
            sizeWatch.Renamed+=OnSizeChange;sizeWatch.Error+=(s,e)=>Interlocked.Exchange(ref sizeDirty,1);
            sizeWatch.EnableRaisingEvents=true;
        } catch(Exception ex) {
            if(!(ex is IOException || ex is UnauthorizedAccessException || ex is ArgumentException || ex is System.ComponentModel.Win32Exception))throw;
            if(sizeWatch!=null)sizeWatch.Dispose();
            sizeWatch=null;
        }
    }
    static string sizeCacheFolder=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"Diffcut Tool","SizeCache");
    readonly SizeCache sizeCache=new SizeCache(sizeCacheFolder,Base);
    ContextMenuStrip diskMenu;
    string diskHint;
    void RenderSize(Game game,DiskLayer.Stats stats,bool cached) {
        long before=game.OriginalBytes>0?game.OriginalBytes:stats==null?0:stats.Logical;
        long after=stats!=null?stats.Actual:game.PackedBytes;
        bool known=stats!=null || game.PackedBytes>0;
        string label=known?CompressionRatio.Describe(before,after):"—";
        double? ratio=known && before>0?(double?)(100.0*after/before):null;
        string status=stats!=null?stats.Label.Trim():game.NtfsEnabled?"NTFS":"";
        string hint=known?
            (game.OriginalBytes>0?"入库前 ":"逻辑大小 ")+CompressionRatio.Format(before)+
            (cached?" · 上次占用 ":" · 当前占用 ")+CompressionRatio.Format(after)+"（百分比为剩余占比）\r\n"+
            (status==""?(cached?"上次记录":"未发现磁盘压缩"):status)+" · 点击管理":
            "暂无历史体积 · 点击管理磁盘压缩";
        if(diskHint!=hint){diskHint=hint;tip.SetToolTip(diskButton,hint);}
        if(label==sizeLabel && ratio==measuredRatio && status==diskStatus)return;
        sizeLabel=label;measuredRatio=ratio;diskStatus=status;
        Invalidate(new Rectangle(375,175,657,109));
    }
    async void ShowGameSize(Game game,bool force=false) {
        if(IsDisposed || Disposing)return;
        if(game==null){StopMeasure();return;}
        bool paused=busy || launching!=0;
        bool same=game==sizeGame;
        if(same && !force && !paused)return;
        string key=SizeCache.Key(game);
        if(!same || paused){
            StopMeasure();
            RenderSize(game,sizeCache.Get(key),true);
            if(paused)return;
        }else if(measuring!=null)measuring.Cancel();
        sizeGame=game;
        using(var request=new CancellationTokenSource()){
            measuring=request;
            try{
                await Task.Delay(force?35:150,request.Token);
                if(sizeWatch==null && InsideLibrary(game.Root))WatchSize(game.Root);
                var t=await Task.Run(()=>DiskLayer.Measure(game.Root,request.Token),request.Token);
                if(request.IsCancellationRequested || measuring!=request || IsDisposed || Disposing ||
                   game!=sizeGame || game!=list.SelectedItem || busy || launching!=0)return;
                sizeCache.Put(key,t);
                RenderSize(game,t,false);
            }catch(OperationCanceledException){}
             catch(Exception ex){
                if(!request.IsCancellationRequested && !IsDisposed && !Disposing && game==sizeGame && measuring==request){
                    diskHint="刷新失败，保留上次数据。可在「磁盘压缩」中重试。\r\n"+ex.Message;
                    tip.SetToolTip(diskButton,diskHint);
                }
            }finally{
                if(measuring==request){measuring=null;nextMeasure=DateTime.UtcNow.AddSeconds(2);}
            }
        }
    }
    // A ToolStripDropDown still uses its handle after Closed. The form owns
    // this one menu and actions run only after the mouse event has unwound.
    void QueueDiskAction(ContextMenuStrip menu,bool lzx,bool release,bool refreshOnly,bool mediaOnly=false){
        var game=menu.Tag as Game;
        if(game==null || IsDisposed || Disposing || !IsHandleCreated)return;
        BeginInvoke(new Action(()=>{
            if(IsDisposed || Disposing || busy || launching!=0 || list.SelectedIndices.Count!=1 ||
               list.SelectedItem!=game)return;
            if(refreshOnly)ShowGameSize(game,true);
            else ConfirmDisk(game,lzx,release,mediaOnly);
        }));
    }
    ContextMenuStrip DiskMenu(Game game){
        if(diskMenu==null){
            var menu=new ContextMenuStrip{ShowImageMargin=false,Font=Font};
            foreach(bool lzx in new[]{false,true}){
                if(lzx)menu.Items.Add(new ToolStripSeparator());
                foreach(bool undo in new[]{false,true}){
                    bool mode=lzx,release=undo;
                    string text=(undo?"解除 ":"启用 ")+(lzx?"LZX":"NTFS")+(lzx&&!undo?"（仅静态资源）":"");
                    menu.Items.Add(text,null,(s,e)=>QueueDiskAction(menu,mode,release,false));
                }
            }
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("启用 LZX（仅影音和资源包）",null,(s,e)=>QueueDiskAction(menu,true,false,false,true));
            menu.Items.Add("解除 LZX（仅影音和资源包）",null,(s,e)=>QueueDiskAction(menu,true,true,false,true));
            menu.Items.Add(new ToolStripSeparator());
            menu.Items.Add("刷新体积",null,(s,e)=>QueueDiskAction(menu,false,false,true));
            diskMenu=menu;
        }
        diskMenu.Tag=game;
        return diskMenu;
    }
    void OpenDiskMenu(){
        var game=list.SelectedItem as Game;
        if(game==null || busy || launching!=0 || list.SelectedIndices.Count!=1)return;
        DiskMenu(game).Show(diskButton,new Point(0,diskButton.Height));
    }

    bool inspectingDisk;
    async void ConfirmDisk(Game game,bool lzx,bool undo,bool mediaOnly=false){
        if(game==null || inspectingDisk || busy || launching!=0 || list.SelectedIndices.Count!=1 || list.SelectedItem!=game)return;
        string action=(undo?"解除 ":"启用 ")+(lzx?"LZX":"NTFS")+" 压缩"+(mediaOnly?"（仅影音和资源包）":"");
        try {
            DiskLayer.Preview preview=null;
            string detail=(mediaOnly?"仅解除影音和资源包中符合条件的 LZX。":"仅解除所选格式。")+"磁盘占用可能增加。";
            if(!undo){
                if(!InsideLibrary(game.Root) || !File.Exists(game.exe) || Linked(game.exe) ||
                    !Paths.Equals(LibraryEntry(game.Root),game.exe))throw new IOException("游戏入口已变化。");
                inspectingDisk=true;
                Append("正在后台检查现有压缩  "+game.Title);
                try {
                    preview=await Task.Run(()=>DiskLayer.Inspect(game.Root,lzx,mediaOnly,CancellationToken.None));
                } finally { inspectingDisk=false; }
                if(IsDisposed || Disposing || busy || launching!=0 || list.SelectedIndices.Count!=1 || list.SelectedItem!=game)return;
                detail=preview.Notice();
                if(mediaOnly)detail+="\r\n含 Unity .resource / Bundle、PAC、RBPACK、PCK 等整包，不转码。";
                if(preview.Compressed>0)action+=" · 检测到已有压缩";
            }
            if(MessageBox.Show(this,"《"+game.Title+"》\r\n"+detail+"\r\n\r\n请先关闭游戏。继续？",action,
                 MessageBoxButtons.OKCancel,MessageBoxIcon.Information,MessageBoxDefaultButton.Button2)!=DialogResult.OK)return;
            await ChangeDisk(game,lzx,undo,mediaOnly,preview);
        } catch(OperationCanceledException){Append("已停止，已处理的文件保持当前状态。");}
          catch(Exception ex){if(!IsDisposed && !Disposing)Error(action+"失败："+ex.GetBaseException().Message);}
    }
    internal Task ReleaseNtfsFor(Game game){return ChangeDisk(game,false,true);}
    internal async Task ChangeDisk(Game game,bool lzx,bool undo,bool mediaOnly=false,DiskLayer.Preview preview=null){
        if(busy || launching!=0 || !InsideLibrary(game.Root) || !File.Exists(game.exe) || Linked(game.exe)
           || !Paths.Equals(LibraryEntry(game.Root),game.exe))throw new IOException("游戏入口已变动或正在使用，请刷新后重试。");
        running=new CancellationTokenSource();
        scanVersion++;
        restoring=busy=compressingFiles=true;
        try {
            ShowSelection();
            var token=running.Token;
            Append((undo?"正在解除 ":"正在启用 ")+(lzx?"LZX":"NTFS")+"  "+game.Title);
            if(!undo){
                if(preview==null || preview.Lzx!=lzx || preview.Media!=mediaOnly || !Paths.Equals(preview.Root,game.Root))
                    throw new IOException("压缩范围已变化，请重新选择。");
                if(preview.Compressed>preview.Outside)Append("逐文件解除旧压缩并重新压缩…");
                var result=await Task.Run(()=>DiskLayer.Execute(preview,token),token);
                Append(result.Describe(lzx));
                if(result.Failed>0)throw new IOException(result.First+"；请关闭占用文件的程序后重试。");
            }else if(lzx){
                var result=await Task.Run(()=>mediaOnly?DiskLayer.ApplyMedia(game.Root,token,undo):DiskLayer.Apply(game.Root,token,undo),token);
                if(mediaOnly)Append("仅影音和资源包 · 无损磁盘处理，不改变编码");
                Append(result.Describe(undo));
                if(result.Failed>0)throw new IOException(result.First+"，可重试未处理的文件。");
            }else{
                var result=await Task.Run(()=>NtfsCompression.Apply(game.Root,token,undo?game.exe:null),token);
                if(result.Skip!=null)throw new IOException(result.Skip);
                Append(undo?"已解除 NTFS 压缩  "+result.Count+" 个文件":result.Describe());
                if(result.Failed!=0)throw new IOException(result.Failed+" 个文件未处理，可重试。");
            }
        }finally{
            running.Dispose();running=null;
            compressingFiles=restoring=busy=false;
            if(!IsDisposed){RefreshLibrary();ShowSelection();}
        }
    }
}
