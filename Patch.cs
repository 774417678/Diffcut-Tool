using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Security.Authentication;
using System.Security.Cryptography;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class Patch {
    const string Repo = "774417678/Diffcut-Tool";
    const int Limit = 32 * 1024 * 1024;
    const int FullLimit = 256 * 1024 * 1024;
    internal bool Full;
    internal string Url, Digest;
    internal int Size;

    internal static Patch Parse(string json, Version target, bool allowDelta = true) {
        if (target <= UpdateCheck.Current || UpdateCheck.ParseStable(json) != target) return null;
        var info = new JavaScriptSerializer().Deserialize<Dictionary<string,object>>(json);
        return (allowDelta ? Find(info,target,false) : null) ?? Find(info,target,true);
    }

    static Patch Find(Dictionary<string,object> info, Version target, bool full) {
        var name = full ? "Diffcut-Tool-v" + target + "-Windows-x64.zip" : "Diffcut-v" + UpdateCheck.Current + "-to-v" + target + ".zip";
        string url = "https://github.com/" + Repo + "/releases/download/v" + target + "/" + name;
        object items;
        if (!info.TryGetValue("assets", out items) || !(items is System.Collections.IEnumerable)) return null;
        foreach (var item in (System.Collections.IEnumerable)items) {
            var asset = item as Dictionary<string,object>;
            object n, u, d, s;
            if (asset == null || !asset.TryGetValue("name", out n) || !name.Equals(n)
                || !asset.TryGetValue("browser_download_url", out u) || !url.Equals(u)
                || !asset.TryGetValue("size", out s) || !(s is int) || (int)s <= 0 || (int)s > (full ? FullLimit : Limit)
                || !asset.TryGetValue("digest", out d) || !(d is string)
                || !System.Text.RegularExpressions.Regex.IsMatch((string)d, @"\Asha256:[a-f0-9]{64}\z")) continue;
            return new Patch { Full=full, Url=url, Digest=((string)d).Substring(7), Size=(int)s };
        }
        return null;
    }

    internal static HttpClient Client(int limit, int seconds) {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false, SslProtocols=SslProtocols.Tls12 });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Diffcut-Tool/" + UpdateCheck.Current);
        client.Timeout = TimeSpan.FromSeconds(seconds);
        client.MaxResponseContentBufferSize = limit;
        return client;
    }

    static string Hex(byte[] b){return BitConverter.ToString(b).Replace("-","").ToLowerInvariant();}
    internal string Cached(string folder,CancellationToken token){
        foreach(var f in Directory.EnumerateFiles(folder,".dt-*.zip")){
            token.ThrowIfCancellationRequested();
            if(!System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(f),@"\A\.dt-[0-9a-f]{32}\.zip\z"))continue;
            try{
                var info=new FileInfo(f);
                if(info.Length!=Size || (info.Attributes&FileAttributes.ReparsePoint)!=0)continue;
                using(var source=File.OpenRead(f))using(var sha=SHA256.Create()){
                    byte[] buf=new byte[131072];int n;
                    while((n=source.Read(buf,0,buf.Length))>0){token.ThrowIfCancellationRequested();sha.TransformBlock(buf,0,n,null,0);}
                    sha.TransformFinalBlock(buf,0,0);
                    if(source.Length==Size && Hex(sha.Hash)==Digest)return f;
                }
            }catch(IOException){}catch(UnauthorizedAccessException){}
        }
        return null;
    }
    internal async Task Download(HttpClient client,string file,CancellationToken token,IProgress<int> progress=null){
        Uri next=new Uri(Url);
        using(var deadline=CancellationTokenSource.CreateLinkedTokenSource(token)){
            deadline.CancelAfter(client.Timeout);
            var ct=deadline.Token;
            for(int i=0;i<4;i++){
                using(var response=await client.GetAsync(next,HttpCompletionOption.ResponseHeadersRead,ct).ConfigureAwait(false)){
                    if((int)response.StatusCode>=300 && (int)response.StatusCode<400){
                        next=response.Headers.Location;
                        if(next==null || !next.IsAbsoluteUri || next.Scheme!="https" || !next.IsDefaultPort || next.UserInfo!=""
                            || (next.Host!="release-assets.githubusercontent.com" && next.Host!="objects.githubusercontent.com"))break;
                        continue;
                    }
                    response.EnsureSuccessStatusCode();
                    var len=response.Content.Headers.ContentLength;
                    if(len.HasValue && len.Value!=Size)throw new InvalidDataException("更新包长度与发布信息不符。");
                    bool created=false,ok=false;
                    try{
                        using(ct.Register(response.Dispose))
                        using(var input=await response.Content.ReadAsStreamAsync().ConfigureAwait(false))
                        using(var hash=SHA256.Create())
                        using(var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,131072,FileOptions.SequentialScan)){
                            created=true;
                            byte[] buf=new byte[131072];int total=0,n,last=-1;
                            while((n=await input.ReadAsync(buf,0,buf.Length,ct).ConfigureAwait(false))>0){
                                ct.ThrowIfCancellationRequested();
                                if(n>Size-total)throw new InvalidDataException("更新包超出发布大小。");
                                hash.TransformBlock(buf,0,n,null,0);output.Write(buf,0,n);total+=n;
                                int percent=(int)(100L*total/Size);
                                if(progress!=null && percent!=last){progress.Report(total);last=percent;}
                            }
                            hash.TransformFinalBlock(buf,0,0);
                            if(total!=Size || Hex(hash.Hash)!=Digest)throw new InvalidDataException("更新包大小或 SHA-256 校验失败。");
                            output.Flush(true);ct.ThrowIfCancellationRequested();
                        }
                        ok=true;return;
                    }catch(Exception){
                        token.ThrowIfCancellationRequested();
                        if(ct.IsCancellationRequested)throw new TimeoutException("更新下载超时，请重试。");
                        throw;
                    }finally{if(created && !ok)try{File.Delete(file);}catch(IOException){}catch(UnauthorizedAccessException){}}
                }
            }
        }
        throw new IOException("异常的更新下载地址。");
    }
}

public partial class Library {
    bool updating;
    async void CleanupUpdate(string worker){await CleanupStage(worker);}
    async void Upgrade(Version target) {
        if (updating) return;
        if (busy || launching!=0 || queue.Count!=0) { Error("请先完成当前操作并清空待处理队列。"); return; }
        string path = null, worker = null;bool own=false;
        var token = update.Token;
        try {
            updating=true; Append("正在查找适用的更新包…");
            string script = Path.Combine(Base,"update.py");
            Patch patch;
            using (var api = Patch.Client(512*1024, 12)) {
                var json = await Task.Run(()=>api.GetStringAsync("https://api.github.com/repos/774417678/Diffcut-Tool/releases/latest"));
                patch = Patch.Parse(json,target,File.Exists(script));
            }
            if (IsDisposed || token.IsCancellationRequested || busy || launching!=0 || queue.Count!=0) return;
            if (patch==null) {
                if (MessageBox.Show(this,"没有可安全验证的更新包，是否查看发布页？",Text,MessageBoxButtons.YesNo)==DialogResult.Yes)
                    Process.Start(new ProcessStartInfo(UpdateCheck.ReleasePage){ UseShellExecute=true });
                return;
            }
            string mode = patch.Full ? "完整包（无匹配增量包）" : "增量包";
            if (MessageBox.Show(this,"安装"+mode+"并重启启动器？\r\nv"+UpdateCheck.Current+" → v"+target+"  ·  "+(patch.Size/1048576.0).ToString("F1")+" MiB\r\n请先退出游戏。安装时将一并退出托盘。不会覆盖游戏库、运行库或设置。",Text,MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
            if (!File.Exists(Python)) throw new IOException("缺少便携 Python。请从发布页下载完整包，关闭程序后覆盖安装。");
            string interpreter=Python;
            Exception failure=null;
            using(var cancel=CancellationTokenSource.CreateLinkedTokenSource(token))
            using(var dialog=new Form{Text="Diffcut Tool · 更新",ClientSize=new System.Drawing.Size(440,135),StartPosition=FormStartPosition.CenterParent,
                FormBorderStyle=FormBorderStyle.FixedDialog,MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false,Font=Font}) {
                token=cancel.Token;
                var label=new Label{Left=18,Top=15,Width=405,Height=29,Text="正在检查已下载的更新包…"};
                var bar=new ProgressBar{Left=18,Top=49,Width=404,Height=18,Style=ProgressBarStyle.Marquee};
                var stop=new Button{Left=322,Top=83,Width=100,Height=34,Text="取消"};
                dialog.Controls.AddRange(new Control[]{label,bar,stop});
                bool done=false;
                stop.Click+=(s,e)=>{stop.Enabled=false;label.Text="正在取消…";cancel.Cancel();};
                dialog.FormClosing+=(s,e)=>{if(!done){e.Cancel=true;stop.PerformClick();}};
                dialog.Shown+=async (s,e)=>{
                    try {
                        path=await Task.Run(()=>patch.Cached(Base,token),token);
                        if(path==null){
                            string candidate=Path.Combine(Base,".dt-"+Guid.NewGuid().ToString("N")+".zip");
                            bar.Style=ProgressBarStyle.Continuous;label.Text="正在下载并校验"+mode+"…";
                            var progress=new Progress<int>(n=>{
                                if(done || token.IsCancellationRequested || bar.IsDisposed || bar.Style!=ProgressBarStyle.Continuous)return;
                                bar.Value=(int)(100L*n/patch.Size);
                                label.Text=String.Format("下载并校验  {0:F1} / {1:F1} MiB   {2}%",n/1048576.0,patch.Size/1048576.0,bar.Value);
                            });
                            using(var client=Patch.Client(patch.Size,patch.Full?600:90))
                                await Task.Run(()=>patch.Download(client,candidate,token,progress),token);
                            path=candidate;own=true;
                        }
                        token.ThrowIfCancellationRequested();
                        bar.Style=ProgressBarStyle.Marquee;label.Text="校验完成，正在准备安装组件…";
                        if(patch.Full){
                            worker=Path.Combine(Path.GetTempPath(),"Diffcut-update-"+Guid.NewGuid().ToString("N"));
                            interpreter=Path.Combine(worker,"python.exe");script=Path.Combine(worker,"update.py");
                            await Task.Run(()=>{
                                CopyTree(Path.GetDirectoryName(Python),worker,token,new byte[1024*1024]);
                                using(var bootstrap=typeof(Patch).Assembly.GetManifestResourceStream("UpdateBootstrap.py")) {
                                    if(bootstrap==null)throw new IOException("主程序缺少完整包安装组件。");
                                    using(var f=new FileStream(script,FileMode.CreateNew,FileAccess.Write,FileShare.None))bootstrap.CopyTo(f);
                                }
                            },token);
                        }
                    }catch(Exception ex){if(!token.IsCancellationRequested)failure=ex;}
                    finally {done=true;dialog.Close();}
                };
                dialog.ShowDialog(this);
                if(failure!=null)throw failure;
                if(!done || token.IsCancellationRequested || IsDisposed)return;
                if(busy || launching!=0 || queue.Count!=0)throw new IOException("请等待当前操作结束。");
            }
            var args = "-I -B \""+script+"\" "+Process.GetCurrentProcess().Id+" \""+path+"\" "+patch.Digest+" "+UpdateCheck.Current+" "+target+(patch.Full?" full \""+Base.TrimEnd('\\')+"\"":"");
            LanHost.HandOffUpdate(this,()=>{
                using (var child=Process.Start(new ProcessStartInfo(interpreter,args){ WorkingDirectory=Base,UseShellExecute=false,CreateNoWindow=true })) {
                    if (child==null) throw new IOException("无法启动更新组件。");
                }
                path=worker=null;
            });
            Close();
        } catch (Exception ex) {
            if (!IsDisposed) Error("更新未安装："+ex.Message);
        } finally {
            if(own && path!=null)try{File.Delete(path);}catch(IOException){}catch(UnauthorizedAccessException){}
            if(worker!=null)CleanupUpdate(worker);
            updating=false;
        }
    }
}
