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

    internal async Task<byte[]> Download(HttpClient client, CancellationToken token) {
        Uri next = new Uri(Url);
        for (int i=0; i<4; ++i) {
            using (var response = await client.GetAsync(next,token).ConfigureAwait(false)) {
                if ((int)response.StatusCode >= 300 && (int)response.StatusCode < 400) {
                    next = response.Headers.Location;
                    if (next==null || !next.IsAbsoluteUri || next.Scheme!="https" || !next.IsDefaultPort || next.UserInfo!=""
                        || (next.Host!="release-assets.githubusercontent.com" && next.Host!="objects.githubusercontent.com")) break;
                    continue;
                }
                response.EnsureSuccessStatusCode();
                byte[] bytes = await response.Content.ReadAsByteArrayAsync().ConfigureAwait(false);
                using (var hash=SHA256.Create()) {
                    if (bytes.Length!=Size || BitConverter.ToString(hash.ComputeHash(bytes)).Replace("-","").ToLowerInvariant()!=Digest)
                        throw new InvalidDataException("更新包大小或 SHA-256 校验失败。");
                }
                return bytes;
            }
        }
        throw new IOException("异常的更新下载地址。");
    }
}

public partial class Library {
    bool updating;
    async void Upgrade(Version target) {
        if (updating) return;
        if (busy || launching!=0 || queue.Count!=0) { Error("请先完成当前操作并清空待处理队列。"); return; }
        string path = null, worker = null;
        var token = update.Token;
        try {
            updating=true; Enabled=false; Append("正在查找适用的更新包…");
            string script = Path.Combine(Base,"update.py");
            Patch patch;
            using (var api = Patch.Client(512*1024, 12)) {
                var json = await Task.Run(()=>api.GetStringAsync("https://api.github.com/repos/774417678/Diffcut-Tool/releases/latest"));
                patch = Patch.Parse(json,target,File.Exists(script));
            }
            if (IsDisposed || token.IsCancellationRequested) return;
            if (patch==null) {
                if (MessageBox.Show(this,"没有可安全验证的更新包，是否查看发布页？",Text,MessageBoxButtons.YesNo)==DialogResult.Yes)
                    Process.Start(new ProcessStartInfo(UpdateCheck.ReleasePage){ UseShellExecute=true });
                return;
            }
            string mode = patch.Full ? "完整包（无匹配增量包）" : "增量包";
            if (MessageBox.Show(this,"下载"+mode+"并重启启动器？\r\nv"+UpdateCheck.Current+" → v"+target+"  ·  "+Math.Ceiling(patch.Size/1024.0)+" KiB\r\n请先退出游戏及其他启动器。不会覆盖游戏库、运行库或设置。",Text,MessageBoxButtons.OKCancel)!=DialogResult.OK) return;
            if (!File.Exists(Python)) throw new IOException("缺少便携 Python。请从发布页下载完整包，关闭程序后覆盖安装。");
            Append("正在下载并校验"+mode+"…");
            byte[] bytes;
            using (var client=Patch.Client(patch.Size,patch.Full?600:90)) bytes=await Task.Run(()=>patch.Download(client,token));
            if (IsDisposed || token.IsCancellationRequested || busy || launching!=0 || queue.Count!=0) return;
            string candidate = Path.Combine(Base,".dt-"+Guid.NewGuid().ToString("N")+".zip");
            using (var file = new FileStream(candidate,FileMode.CreateNew,FileAccess.Write,FileShare.None)) {
                path=candidate; file.Write(bytes,0,bytes.Length); file.Flush(true);
            }
            string interpreter=Python;
            if (patch.Full) {
                // Run from a private copy so Windows does not lock the interpreter being upgraded.
                worker=Path.Combine(Path.GetTempPath(),"Diffcut-update-"+Guid.NewGuid().ToString("N"));
                string staging=worker;
                await Task.Run(()=>CopyTree(Path.GetDirectoryName(Python),staging,token,new byte[1024*1024]));
                if (IsDisposed || token.IsCancellationRequested) return;
                interpreter=Path.Combine(worker,"python.exe");
                string copied=Path.Combine(worker,"update.py");
                using (var bootstrap=typeof(Patch).Assembly.GetManifestResourceStream("UpdateBootstrap.py")) {
                    if (bootstrap==null) throw new IOException("主程序缺少完整包安装组件。");
                    using (var file=new FileStream(copied,FileMode.CreateNew,FileAccess.Write,FileShare.None))
                        bootstrap.CopyTo(file);
                }
                script=copied;
            }
            var args = "-I -B \""+script+"\" "+Process.GetCurrentProcess().Id+" \""+path+"\" "+patch.Digest+" "+UpdateCheck.Current+" "+target+(patch.Full?" full \""+Base.TrimEnd('\\')+"\"":"");
            using (var child=Process.Start(new ProcessStartInfo(interpreter,args){ WorkingDirectory=Base,UseShellExecute=false,CreateNoWindow=true })) {
                if (child==null) throw new IOException("无法启动更新组件。");
            }
            path=worker=null;
            Close();
        } catch (Exception ex) {
            if (!IsDisposed) Error("更新未安装："+ex.Message);
        } finally {
            if (path!=null) try { File.Delete(path); } catch (IOException) { }
            if (worker!=null) try { Directory.Delete(worker,true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
            updating=false;
            if (!IsDisposed) Enabled=true;
        }
    }
}
