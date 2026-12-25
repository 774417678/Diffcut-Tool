using System;
using System.Drawing;
using System.IO;
using System.Diagnostics;
using System.Windows.Forms;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Reflection;
[assembly: AssemblyTitle("Diffcut Tool")]
[assembly: System.Runtime.Versioning.TargetFramework(".NETFramework,Version=v4.8")]
[assembly: AssemblyProduct("Diffcut Tool")]
[assembly: AssemblyVersion("2.7.3.0")]
public class Game {
 public string exe,name,engine,kind;
 public double? Ratio {get;private set;}
 public string QueueLabel {get{return name+"   /   "+engine;}}
 public string Root {get{return Path.GetDirectoryName(exe);}}
 public bool Has(string x){return File.Exists(Path.Combine(Root,x));}
 public static Game Read(string path,string title=null){
  var g=new Game{exe=Path.GetFullPath(path),engine="Windows",kind="原版"};var d=g.Root;g.name=title??Path.GetFileName(d);
  var data=Path.GetFileNameWithoutExtension(path)+"_Data";
  if(Directory.Exists(Path.Combine(d,data))){g.engine="Unity";if(g.Has(data+"/data.unity3d"))g.kind="UnityFS";}
  else if(g.Has("js/rmmz_core.js")||g.Has("www/js/rmmz_core.js"))g.engine="MZ";
  else if(g.Has("www/js/rpg_core.js")||g.Has("js/rpg_core.js"))g.engine="MV";
  else if(g.Has(".diffcut-rgss/index.json")){
   g.kind="RGSS";
   var tag=Path.Combine(d,".diffcut-rgss/engine.txt");
   try { if(File.Exists(tag) && new FileInfo(tag).Length<=16)g.engine=File.ReadAllText(tag).Trim(); } catch(IOException) {} catch(UnauthorizedAccessException) {}
   if(!g.IsRgss)g.engine="RGSS";
  }
  else if(g.Has("Game.rgss2a")||g.Has("RGSS202E.dll")||g.Has("Data/Scripts.rvdata"))g.engine="VX";
  else if(g.Has("Game.rgss3a")||g.Has("System/RGSS300.dll")||g.Has("System/RGSS301.dll")||g.Has("RGSS301.dll")||g.Has("Data/Scripts.rvdata2"))g.engine="VX Ace";
  else if(g.Has("Game.rgssad")||g.Has("mkxp.conf")||g.Has("Data/Scripts.rxdata"))g.engine="XP";
  if(g.engine=="MV"||g.engine=="MZ"){
   var core=g.engine=="MV"?"rpg_core.js":"rmmz_core.js";
   var js=g.Has("www/js/"+core)?"www/js/":"js/";
   if(g.Has(js+"cgt-index.json")&&(g.Has(js+"cgt-delta.js") || g.ExternalLoader))g.kind="Delta";
   if(g.Has(js+"cgt-webp.json"))g.kind=g.kind=="Delta"?"Delta + WebP":"WebP";
   if(g.Has(js+"cgt-audio.json"))g.kind=g.kind=="原版"?"音频":g.kind+" + 音频";
   if(g.ExternalLoader)g.kind="DCTool 裁剪版";
   if(g.Shared)g.kind=g.kind=="原版"?"公共 NW.js":g.kind+" + 公共 NW.js";
  }
  if(g.kind=="原版"&&(g.Has("Start-RVF.cmd")||g.Has("Audio.rvf")||g.Has("game.rvf")))g.kind="RVF";
  g.Ratio=CompressionRatio.Read(d);
  return g;
 }
 public const string Marker=".diffcut-nw";
 public bool ExternalLoader {get{return (engine=="MV" || engine=="MZ") && Has(".diffcut-loader");}}
 public bool HasDelta {get{return Has("js/cgt-index.json") || Has("www/js/cgt-index.json");}}
 public bool UsesDeltaLoader {get{return (engine=="MV" || engine=="MZ") && HasDelta && (ExternalLoader || kind.StartsWith("Delta",StringComparison.Ordinal));}}
 public bool ExperimentalDelta {get{return engine=="XP" || engine=="VX Ace";}}
 public bool IsRgss {get{return engine=="XP" || engine=="VX" || engine=="VX Ace";}}
 public bool ProcessedRpg {get{return kind=="RGSS" || ExternalLoader || kind=="Delta" || kind=="Delta + WebP" || kind=="WebP" || kind=="音频" || kind.EndsWith(" + 音频",StringComparison.Ordinal);}}
 public bool Shared { get {return String.Equals(Path.GetFileName(exe),Marker,StringComparison.OrdinalIgnoreCase);} }
 public string RuntimeKey(){
  if(!Shared || new FileInfo(exe).Length>80 || (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0)throw new IOException("公共运行库标识无效。");
  var key=File.ReadAllText(exe).Trim();
  if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A(?:nwjs-(?:sdk-)?v[0-9]+\.[0-9]+\.[0-9]+-win-x64|nw-local-[a-f0-9]{64})\z"))throw new IOException("公共运行库标识无效。");
  return key;
 }
 public string Route(){if(Shared)return "公共 NW.js / "+RuntimeKey();if(kind!="RVF")return Path.GetFileName(exe);if(engine=="XP"&&Has("launch.py"))return "launch.py";return "Start-RVF.cmd";}
 public Process Launch(string verifiedKey=null,int deltaWorkers=StoragePaths.DefaultDeltaWorkers,bool deltaDirect=false){
  var p=LaunchInfo(verifiedKey,deltaWorkers,deltaDirect);
  var child=Process.Start(p);if(p.RedirectStandardInput)child.StandardInput.Close();return child;
 }
 internal ProcessStartInfo LaunchInfo(string verifiedKey,int deltaWorkers,bool deltaDirect=false){
  if(!File.Exists(exe))throw new IOException("找不到游戏程序，请重新添加。");var now=Read(exe);if(now.kind!=kind||now.engine!=engine)throw new IOException("游戏文件发生变动，请重新添加。");
  var p=new ProcessStartInfo(exe){WorkingDirectory=Root,UseShellExecute=false};
  p.EnvironmentVariables.Remove("DIFFCUT_NW_ROOT");
  p.EnvironmentVariables.Remove("DIFFCUT_RPG_HOME");
  p.EnvironmentVariables.Remove("DCTOOL_DELTA_DIRECT");
  p.EnvironmentVariables.Remove("DCTOOL_PNG_HOME");
  p.EnvironmentVariables.Remove("DCTOOL_PNG_NATIVE");
  if(UsesDeltaLoader){
   var codecHome=Path.Combine(Library.Base,"rpg");
   if(File.Exists(Path.Combine(codecHome,"cgt-png-native.node")) || File.Exists(Path.Combine(codecHome,"cgt-png","cgt-png-native.node")))p.EnvironmentVariables["DCTOOL_PNG_HOME"]=codecHome;
   p.EnvironmentVariables["DCTOOL_DELTA_WORKERS"]=StoragePaths.ValidDeltaWorkers(deltaWorkers).ToString(System.Globalization.CultureInfo.InvariantCulture);
   if(deltaDirect && engine=="MV")p.EnvironmentVariables["DCTOOL_DELTA_DIRECT"]="1";
  }
  if(ExternalLoader){
   var home=Path.Combine(Library.Base,"rpg");
   if(!HasDelta || !File.Exists(Path.Combine(home,"delta-bridge.js")) || !File.Exists(Path.Combine(home,"cgt-png","png.js")))
    throw new IOException("DCTool 差分加载组件或游戏索引不完整，请检查工具版本与导出文件。");
   p.EnvironmentVariables["DIFFCUT_RPG_HOME"]=home;
  }
  if(Shared){
   if(verifiedKey!=RuntimeKey() || (engine!="MV" && engine!="MZ") || !Has("package.json") || Has("nw.dll"))throw new IOException("公共运行库或游戏入口未通过校验。");
   p.FileName=Path.Combine(Library.RuntimeFolder,verifiedKey,"nw.exe");
   p.EnvironmentVariables["DIFFCUT_NW_ROOT"]=Root;
  }
  if(ProcessedRpg || Shared){
   var profile=Path.Combine(Root,".delta-user");var temp=Path.Combine(profile,"temp");
   try{Directory.CreateDirectory(temp);Directory.CreateDirectory(Path.Combine(profile,"profile"));}
   catch(UnauthorizedAccessException){
    using(var hash=System.Security.Cryptography.SHA256.Create()){
     var id=BitConverter.ToString(hash.ComputeHash(Encoding.UTF8.GetBytes(Root.ToUpperInvariant()))).Replace("-","").Substring(0,24);
     profile=Path.Combine(Library.Base,".delta-user",id);
    }
    temp=Path.Combine(profile,"temp");Directory.CreateDirectory(temp);Directory.CreateDirectory(Path.Combine(profile,"profile"));
   }
   p.EnvironmentVariables["TEMP"]=temp;p.EnvironmentVariables["TMP"]=temp;p.EnvironmentVariables.Remove("ELECTRON_RUN_AS_NODE");p.EnvironmentVariables.Remove("NODE_USE_ENV_PROXY");
   p.Arguments="\"--user-data-dir="+Path.Combine(profile,"profile")+"\"";
   if(Shared)p.Arguments+=" \""+Root+"\"";
  }
  if(kind=="RVF"){
   if(!Has(Route())||(!Has("Audio.rvf")&&!Has("game.rvf")))throw new IOException("缺少 RVF 启动器或资源包。");
   if(Route()=="launch.py"){p.FileName=Library.Python;p.Arguments="-B -u launch.py";p.CreateNoWindow=true;p.EnvironmentVariables.Remove("PYTHONHOME");p.EnvironmentVariables.Remove("PYTHONPATH");}
   else{p.FileName=Path.Combine(Environment.SystemDirectory,"cmd.exe");p.Arguments="/d /c Start-RVF.cmd";p.CreateNoWindow=true;p.RedirectStandardInput=true;}
  }
  return p;
 }
}
// A low-integrity parent or executable can prevent the NW.js broker from starting.
// Read the actual child token before an early exit; never change ACLs or sandbox flags.
internal static class NwDiagnostics {
    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(IntPtr process, uint access, out Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token);
    [System.Runtime.InteropServices.DllImport("advapi32.dll")]
    static extern bool GetTokenInformation(Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token, int type, IntPtr info, int size, out int length);
    public static bool IsLowIntegrity(Process process) {
        Microsoft.Win32.SafeHandles.SafeAccessTokenHandle token;
        try {
            if (!OpenProcessToken(process.Handle, 8 /* TOKEN_QUERY */, out token)) return false;
            using (token) {
                // TOKEN_MANDATORY_LABEL plus SECURITY_MAX_SID_SIZE.
                int size = 2 * IntPtr.Size + 68, used;
                var buffer = System.Runtime.InteropServices.Marshal.AllocHGlobal(size);
                try {
                    if (!GetTokenInformation(token, 25 /* TokenIntegrityLevel */, buffer, size, out used)) return false;
                    var sid = new System.Security.Principal.SecurityIdentifier(System.Runtime.InteropServices.Marshal.ReadIntPtr(buffer));
                    return sid.Value == "S-1-16-4096";
                } finally { System.Runtime.InteropServices.Marshal.FreeHGlobal(buffer); }
            }
        } catch (InvalidOperationException) { return false; }
          catch (System.ComponentModel.Win32Exception) { return false; }
    }
}
public partial class Library : Form {
    public static readonly string Base = AppDomain.CurrentDomain.BaseDirectory;
    public static readonly string Python = Path.Combine(Base, @"engine\unityfs-container-portable\python\python.exe");
    static StoragePaths storage = new StoragePaths();
    public static string GameFolder { get { return storage.Games; } }
    public static string RuntimeFolder { get { return storage.Runtimes; } }
    Button locations;
    int launching;
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static readonly StringComparer Paths = StringComparer.OrdinalIgnoreCase;
    readonly List<Game> games = new List<Game>();
    readonly List<Game> queue = new List<Game>();
    readonly ListBox list = new ListBox(), jobs = new ListBox();
    readonly TextBox search = new TextBox(), log = new TextBox();
    readonly System.Threading.CancellationTokenSource update = new System.Threading.CancellationTokenSource();
    readonly CheckBox share = new CheckBox { Text = "共享 NW.js", BackColor=Color.Transparent, Cursor=Cursors.Hand };
    readonly Pick codec = new Pick(Presets.Unity), rpg = new Pick(Presets.Rpg);
    readonly ProgressBar progress = new ProgressBar { MarqueeAnimationSpeed=28 };
    readonly Timer refresh = new Timer { Interval = 900 };
    Button play, folder, compress, copy, discard, preview, restore, runAll, translation;
    bool busy;

    public Library() {
        Text = "Diffcut Tool v" + UpdateCheck.Current;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.None;
        Font = Ink.Type(14);
        ClientSize = new Size(1080, 694);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        try {
            storage = StoragePaths.Load(); storage.Validate();
        } catch (Exception ex) {
            MessageBox.Show("存储目录不可用，请重新选择。\r\n" + ex.Message, Text);
            using (var dialog = new SettingsDialog(new StoragePaths())) {
                if (dialog.ShowDialog() != DialogResult.OK) throw new IOException("未选择可用的存储目录。");
                storage = dialog.Result;
            }
        }
        BuildSurface();

        AllowDrop = true; list.AllowDrop = true; jobs.AllowDrop = true;
        foreach (var target in new Control[] { this, list, jobs }) {
            target.DragEnter += (s,e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            target.DragDrop += (s,e) => EnqueuePaths((string[])e.Data.GetData(DataFormats.FileDrop));
        }
        refresh.Tick += (s,e) => { ApplyTheme(false); RefreshInBackground(); OfferEmbeddedLoaderUpdate(); };
        Shown += async (s,e) => {
            ApplyTheme(true); RefreshLibrary(); refresh.Start();
            CheckEmbeddedLoaders();
            if (!storage.updates) return;
            var token = update.Token;
            var latest = await Task.Run(() => UpdateCheck.CheckAsync(token));
            if (latest == null || token.IsCancellationRequested || IsDisposed || Disposing) return;
            if (!storage.updates) return;
            ButtonAt("发现新版 v" + latest, 298, 20, 184, () =>
                Upgrade(latest), "active");
        };
        FormClosing += (s,e) => { if (busy) { e.Cancel = true; Error(running!=null?"请先点「中断处理」，待清理完成后关闭。":"请等当前游戏维护完成后关闭。"); } };
        FormClosed += (s,e) => { update.Cancel(); update.Dispose(); refresh.Dispose(); };
        using(var process=Process.GetCurrentProcess()) {
            if(NwDiagnostics.IsLowIntegrity(process))Append("启动器以低完整性运行。若无法打开目录或启动游戏，请检查 设置 → 目录权限。建议将可信便携包解压到普通可写目录。");
        }
        ShowSelection();
    }

    T Put<T>(T control, int x, int y, int w, int h) where T : Control {
        control.SetBounds(x, y, w, h); Controls.Add(control); return control;
    }
    void Error(string message) { MessageBox.Show(this, message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
    void Append(string message) {
        if (log.TextLength > 24000) log.Text = log.Text.Substring(12000);
        log.AppendText(message + Environment.NewLine);
    }
    static bool Linked(string path) { return (File.GetAttributes(path) & FileAttributes.ReparsePoint) != 0; }
    static bool ContainsPath(string root, string path) {
        return Paths.Equals(root, path) || path.StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
    static string EntryPoint(string directory) {
        var files = Directory.GetFiles(directory, "*.exe").Where(p => !Linked(p) && !Auxiliary(p)).OrderBy(p => p, Paths).ToArray();
        return files.FirstOrDefault(p => Directory.Exists(Path.Combine(directory, Path.GetFileNameWithoutExtension(p) + "_Data")))
            ?? files.FirstOrDefault(p => Paths.Equals(Path.GetFileName(p), "Game.exe"))
            ?? files.FirstOrDefault(p => Paths.Equals(Path.GetFileName(p), "nw.exe"))
            ?? files.FirstOrDefault(p => Paths.Equals(Path.GetFileNameWithoutExtension(p), Path.GetFileName(directory)))
            ?? (files.Length == 1 ? files[0] : null);
    }
    static string LibraryEntry(string directory) {
        var marker = Path.Combine(directory, Game.Marker);
        if (File.Exists(marker) && !Linked(marker) && File.Exists(Path.Combine(directory, "package.json")) && (!File.Exists(Path.Combine(directory, "nw.dll")) || File.Exists(Path.Combine(directory, ".diffcut-nw.json")))) {
            var shared = Game.Read(marker);
            if (shared.engine == "MV" || shared.engine == "MZ") { shared.RuntimeKey(); return marker; }
        }
        var manifest = Path.Combine(directory, ".diffcut-entry");
        if (File.Exists(manifest) && !Linked(manifest)) {
            var name = File.ReadAllText(manifest).Trim();
            if (name.Length > 0 && name == Path.GetFileName(name) && name.IndexOf(':') < 0 && name.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) {
                var file = Path.Combine(directory, name);
                if (File.Exists(file) && !Linked(file)) return file;
            }
        }
        return EntryPoint(directory);
    }
    int scanVersion;
    bool scanning;
    async void RefreshInBackground() {
        if(scanning || IsDisposed)return;
        scanning=true;
        int version=scanVersion;
        string root=GameFolder;
        try {
            var fresh=await Task.Run(()=>ScanLibrary(root));
            if(!IsDisposed && version==scanVersion && Paths.Equals(root,GameFolder))ApplyScan(fresh);
        } catch(Exception ex) {if(!IsDisposed)Append("刷新游戏库失败："+ex.Message);}
        finally {scanning=false;}
    }
    public void RefreshLibrary() {
        scanVersion++;
        ApplyScan(ScanLibrary(GameFolder));
    }
    static List<Game> ScanLibrary(string root) {
        var fresh = new List<Game>();
        try {
            Directory.CreateDirectory(root);
            if (Linked(root)) throw new IOException("游戏库必须是实际目录。");
            foreach (var dir in Directory.GetDirectories(root).OrderBy(p => p, Paths)) {
                try {
                    if (Path.GetFileName(dir).StartsWith(".dt-", StringComparison.OrdinalIgnoreCase) || Linked(dir)) continue;
                    foreach(var exe in Discover(dir,256))fresh.Add(Game.Read(exe));
                } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { }
            }
            GameNames.Load(root,fresh);
        } catch (IOException) { return null; } catch (UnauthorizedAccessException) { return null; }
        return fresh;
    }
    void ApplyScan(List<Game> fresh) {
        if(fresh==null)return;
        if (fresh.Count == games.Count && fresh.Zip(games, (a,b) => Paths.Equals(a.exe,b.exe) && a.name == b.name && a.engine == b.engine && a.kind == b.kind && a.Ratio == b.Ratio).All(equal => equal)) return;
        games.Clear(); games.AddRange(fresh); TrimArt(); DrawLibrary();
    }
    void DrawLibrary() {
        var active = list.SelectedItem as Game;
        list.BeginUpdate();
        try {
            list.Items.Clear();
            foreach (var g in games.Where(MatchesSearch)) list.Items.Add(g);
            if (list.Items.Count > 0) {
                var match = list.Items.Cast<Game>().FirstOrDefault(g => active != null && Paths.Equals(g.exe, active.exe));
                list.SelectedItem = match ?? (Game)list.Items[0];
            }
        } finally { list.EndUpdate(); }
        list.Invalidate(); ShowSelection();
    }
    void ShowSelection() {
        var g = list.SelectedItem as Game; var job = jobs.SelectedItem as Game;
        list.Visible = list.Items.Count != 0;
        jobs.Visible = queue.Count != 0;
        progress.Visible=busy;
        runAll.Enabled = !busy && queue.Any(item=>!item.ExperimentalDelta);
        restore.Visible = g != null && g.Shared && g.Has(".diffcut-nw.json");
        locations.Enabled = true;
        stop.Visible=running!=null;
        stop.Enabled=running!=null && !running.IsCancellationRequested;
        if(stop.Enabled)stop.Text="中断处理";
        renameGame.Visible=editArt.Visible=g!=null;
        translation.Visible=g!=null && (g.engine=="MV" || g.engine=="MZ") && g.kind!="RVF";
        export.Visible=shortcut.Visible=g!=null;
        export.Enabled=shortcut.Enabled=translation.Enabled=restore.Enabled = !busy && launching == 0;
        play.Enabled = !restoring && launching == 0 && g != null;
        folder.Enabled = g != null;
        play.Visible = folder.Visible = g != null;
        welcome.Visible = g == null;
        compress.Visible = copy.Visible = discard.Visible = runAll.Visible = queue.Count > 0;
        discard.Visible=queue.Count>0 && running==null;
        compress.Enabled = copy.Enabled = discard.Enabled = !busy && job != null;
        if (job!=null && job.ExperimentalDelta) compress.Enabled=false;
        bool canUnity=job!=null && job.engine=="Unity" && Supported(job);
        codec.Visible=preview.Visible=canUnity;
        rpg.Visible=share.Visible=job!=null && job.engine!="Unity" && !job.IsRgss && Supported(job);
        share.Enabled=rpg.Enabled=codec.Enabled=preview.Enabled=!busy;
        Invalidate();
    }
    void PickFolder() {
        using (var picker = new FolderBrowserDialog { Description = "选择游戏根目录", ShowNewFolderButton = false })
            if (picker.ShowDialog() == DialogResult.OK) EnqueuePaths(new[] { picker.SelectedPath });
    }
    async void EnqueuePaths(IEnumerable<string> paths) {
        if(paths==null)return;
        foreach (var path in paths) {
            try {
                var full=Path.GetFullPath(path);
                if(ContainsPath(full,GameFolder))throw new IOException("请选择具体的游戏文件夹。");
                var found=await Task.Run(()=>FindEntries(full));
                if(IsDisposed)return;
                AddEntries(full,found,null);
            } catch (Exception ex) { if(!IsDisposed)Append(ex.Message); }
        }
    }
    static string[] FindEntries(string full) {
        return Directory.Exists(full)?Discover(full,1024).ToArray():new[]{full};
    }
    public void Import(string path, string name = null) {
        var full = Path.GetFullPath(path);
        if (ContainsPath(full, GameFolder)) throw new IOException("请选择具体的游戏文件夹。");
        AddEntries(full,FindEntries(full),name);
    }
    void AddEntries(string full,string[] found,string name) {
        if(ContainsPath(full,GameFolder))throw new IOException("请选择具体的游戏文件夹。");
        if(found.Length==0)throw new IOException("未在当前目录及下级找到游戏，请直接拖入主程序："+full);
        foreach(var entry in found) {
            if(Paths.Equals(Path.GetFileName(entry),Game.Marker)) {
                if(InsideLibrary(Path.GetDirectoryName(entry)))RefreshLibrary();
                else Append("已共享的游戏请连同对应运行库迁移："+Path.GetDirectoryName(entry));
                continue;
            }
            AddEntry(entry,name);
        }
    }
    void AddEntry(string exe,string name) {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe) || Linked(exe))
            throw new IOException("找不到游戏主程序：" + exe + "。可以拖入游戏的 EXE 指定入口。");
        var game = Game.Read(exe, name);
        for(var parent=new DirectoryInfo(game.Root);parent!=null;parent=parent.Parent)
            if(Linked(parent.FullName) || parent.Name.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase))throw new IOException("请拖入实际游戏目录，不能使用链接或临时目录。");
        if (ContainsPath(GameFolder, game.Root) && !Supported(game)) { RefreshLibrary(); return; }
        if (queue.Any(g => Paths.Equals(g.exe, game.exe))) return;
        queue.Add(game); jobs.Items.Add(game); jobs.SelectedItem = game; ShowSelection();
    }
    void Discard() {
        var job = jobs.SelectedItem as Game;
        if (job == null || busy) return;
        var index = jobs.SelectedIndex;
        queue.Remove(job); jobs.Items.Remove(job);
        if (jobs.Items.Count > 0) jobs.SelectedIndex = Math.Min(index, jobs.Items.Count - 1);
        ShowSelection();
    }
    void LogStorage() {
        Append("游戏库：" + GameFolder);
        Append("公共运行库：" + RuntimeFolder);
    }
    void ChooseSettings() {
        var before=storage;
        using (var dialog = new SettingsDialog(storage,busy || launching!=0)) {
            if (dialog.ShowDialog(this) != DialogResult.OK) {
                if(dialog.RequestedUpgrade!=null) Upgrade(dialog.RequestedUpgrade);
                return;
            }
            storage = dialog.Result;
        }
        if (before.level!=storage.level) rpg.SelectedIndex=Array.IndexOf(Presets.Levels,storage.level);
        if (before.unity!=storage.unity) codec.SelectedIndex=storage.unity;
        if (before.withBundles!=storage.withBundles) { jobs.Invalidate(); ShowSelection(); }
        if (before.share!=storage.share) share.Checked=storage.share;
        ApplyTheme(true);
        if (!Paths.Equals(before.Games,GameFolder)) {
            search.Clear(); games.Clear(); TrimArt(); DrawLibrary(); RefreshLibrary(); LogStorage();
        }
        Append(running!=null ? "设置已保存，本批参数不变，下批生效。" : "设置已保存。");
    }
    void OpenLibrary() { Directory.CreateDirectory(GameFolder); OpenFolder(GameFolder); }
    async void ManageTranslation() {
        var g=list.SelectedItem as Game;
        if(busy || launching!=0 || g==null || !translation.Visible)return;
        try {
            string core=g.engine=="MV"?"rpg_core.js":"rmmz_core.js";
            string js=g.Has("www/js/"+core)?"www/js/":"js/";
            bool installed=g.Has(js+"cgt-translation.js") || g.Has(js+"cgt-mtool.js"), off=g.Has("diffcut-translation.off");
            string source=null, action="import";
            using(var d=new Form {Text="加载翻译 · "+g.name,Font=Font,ClientSize=new Size(494,217),
                AutoScaleMode=AutoScaleMode.None,StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,
                MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
                var select=new TileButton(installed?"替换 JSON…":"导入 JSON…","primary",null,delegate {
                    using(var picker=new OpenFileDialog {Title="选择本地翻译 JSON",Filter="JSON 译表|*.json",RestoreDirectory=true,InitialDirectory=g.Root}) {
                        if(picker.ShowDialog(d)!=DialogResult.OK)return;
                        source=picker.FileName;d.DialogResult=DialogResult.OK;
                    }
                });
                var toggle=new TileButton(off?"启用译表":"停用译表","normal",null,delegate {action=off?"enable":"disable";d.DialogResult=DialogResult.OK;});
                var cancel=new TileButton("取消","quiet",null,()=>d.DialogResult=DialogResult.Cancel);
                var status=new Label {Text=(!installed?"尚未接入译表":off?"译表已停用":"已开启译表读取")+"   ·   "+g.name,Tag="accent",AutoEllipsis=true};
                var info=new Label {Text="请先关闭游戏。选择 UTF-8 JSON（原文 → 译文，最大 32 MiB）。\r\n首次导入会备份并修改所选游戏的启动页面，建议选择副本。\r\n替换前备份旧译表，不改数据库或存档。下次启动游戏生效。"};
                status.SetBounds(22,20,450,25);info.SetBounds(22,58,455,84);
                select.SetBounds(22,155,148,40);toggle.SetBounds(180,155,132,40);cancel.SetBounds(365,155,104,40);
                toggle.Enabled=installed;
                d.Controls.AddRange(new Control[]{select,toggle,cancel,status,info});d.CancelButton=cancel;
                d.HandleCreated+=(s,e)=>ink.Apply(d);
                if(d.ShowDialog(this)!=DialogResult.OK)return;
            }
            if(!ValidSelectedFolder(g.Root) || Linked(g.exe) || Game.Read(g.exe).engine!=g.engine)
                throw new IOException("游戏目录发生变化，请重新选择。");
            await ApplyTranslation(g,action,source);
        } catch(Exception ex) { if(!IsDisposed)Error(ex.Message); }
    }
    internal async Task ApplyTranslation(Game game,string action,string source) {
        if(busy || launching!=0 || !InsideLibrary(game.Root) || Linked(game.exe))throw new IOException("请选择游戏库中的可用副本。");
        restoring=busy=true;ShowSelection();
        try {
            Append("加载翻译  "+game.name);
            await RunPython("rpg/translation.py",new {root=game.Root,engine=game.engine,action,source});
        } finally {restoring=busy=false;ShowSelection();}
    }
    async void RestoreRuntime() {
        var g = list.SelectedItem as Game;
        if (busy || g == null || !g.Shared) return;
        if (MessageBox.Show(this, "请先关闭该游戏。按清单恢复原运行程序和依赖？\r\n" + g.name + "\r\n保留图片差分、存档、公共库和追溯清单。", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        restoring=busy=true; ShowSelection();
        try {
            if (!InsideLibrary(g.Root) || Linked(g.exe)) throw new IOException("不能恢复到链接目录。");
            await RunPython("rpg/nw_runtime.py", new { root=g.Root, key=g.RuntimeKey(), rollback=true });
            RefreshLibrary();
        } catch (Exception ex) { Error(ex.Message); }
        finally { restoring=busy=false; ShowSelection(); }
    }
    async void Play() {
        var g = list.SelectedItem as Game;
        if (g == null || restoring || launching != 0) return;
        launching++; ShowSelection();
        try {
            if (!InsideLibrary(g.Root) || Linked(g.exe))
                throw new IOException("游戏必须位于当前游戏库。");
            if (g.kind=="RGSS") {
                await RunPython("rpg/delta.py",new {action="rgss-launch",root=g.Root,exe=Path.GetFileName(g.exe)});
                return;
            }
            string key = null;
            if (g.Shared) {
                key = g.RuntimeKey();
                Append("校验公共运行库  " + key);
                await RunPython("rpg/nw_runtime.py", new { root=g.Root, key });
            }
            using (var p = g.Launch(key,storage.deltaWorkers,storage.deltaDirect)) {
                Append("已创建进程 " + g.name + "  PID " + p.Id);
                if (g.engine == "MV" || g.engine == "MZ") {
                    bool low = NwDiagnostics.IsLowIntegrity(p);
                    for (int i=0; i<60; i++) {
                        await Task.Delay(200);
                        if (IsDisposed) return;
                        p.Refresh();
                        if (p.HasExited || (i >= 5 && p.MainWindowHandle != IntPtr.Zero)) break;
                    }
                    if (p.HasExited) {
                        Append(g.name + " 进程已退出，退出码 0x" + p.ExitCode.ToString("X8") + "，未确认游戏窗口。");
                        if (low && p.ExitCode == unchecked((int)0x80000003))
                            Append("NW.js 以 Windows 低完整性运行，可能导致沙箱初始化失败。请将可信的工具和运行库重新解压或复制到普通可写目录；独立版还需检查游戏程序所在目录。");
                        else Append("请检查游戏或运行库目录中的 debug.log。");
                    }
                    else if (p.MainWindowHandle != IntPtr.Zero) Append("已检测到游戏窗口：" + p.MainWindowTitle);
                    else Append("进程仍在运行，暂未检测到游戏窗口。" );
                }
                if (g.kind == "RVF") {
                    await Task.Run(() => p.WaitForExit());
                    if (!IsDisposed && p.ExitCode != 0) Append("RVF 启动器异常退出。");
                }
            }
        } catch (Exception ex) { if (!IsDisposed) Error(ex.Message); }
        finally { launching--; if (!IsDisposed) ShowSelection(); }
    }
    static bool Supported(Game g) { return Supported(g,storage.withBundles,storage.rgssDelta); }
    static bool Supported(Game g,bool bundles,bool rgssDelta) {
        if (g.ExperimentalDelta) return false;
        if (g.engine=="Unity") return g.kind=="原版" || (bundles && g.kind=="UnityFS");
        return g.kind=="原版" && (g.IsRgss || g.engine=="MV" || g.engine=="MZ");
    }
    static string FreeDestination(string name) {
        var path = Path.Combine(GameFolder, name);
        for (int n = 2; Directory.Exists(path) || File.Exists(path); n++) path = Path.Combine(GameFolder, name + " (" + n + ")");
        return path;
    }
    static bool ImportDelta(Game game) {
        return game.UsesDeltaLoader && !game.Shared;
    }
    async Task ProcessGame(Game g, bool raw, bool dry, Batch batch) {
        var stage=Path.Combine(GameFolder,".dt-"+Guid.NewGuid().ToString("N").Substring(0,16));
        if(Directory.Exists(stage))throw new IOException("临时目录已存在，请重试。");
        Directory.CreateDirectory(stage);
        var cacheStage=Path.Combine(RuntimeFolder,Path.GetFileName(stage));
        bool creatingRuntime=raw ? ImportDelta(g) : batch.Shared && g.engine!="Unity";
        if(creatingRuntime) {
            try {
                if(Linked(RuntimeFolder) || Directory.Exists(cacheStage))throw new IOException("公共库暂存路径不可用。");
                Directory.CreateDirectory(cacheStage);
            } catch { Directory.Delete(stage);throw; }
        }
        var work=BuildCopy(g,raw,dry,batch,stage);
        // C# 5 cannot await in finally. Settle the worker, clean up, then propagate its result.
        await Task.WhenAny(work);
        await CleanupStage(stage);
        if(creatingRuntime)await CleanupStage(cacheStage);
        await work;
    }
    async Task BuildCopy(Game g,bool raw,bool dry,Batch batch,string stage) {
        var token=batch.Token;
        int option=batch.Codec;
        bool unity = g.engine == "Unity";
        string originalName = Path.GetFileName(g.Root);
        long before = !raw && !dry ? await Task.Run(()=>CompressionRatio.TryMeasure(g.Root,token),token) : 0;
        if (originalName.StartsWith(".dt-", StringComparison.OrdinalIgnoreCase)) throw new IOException("目录名使用了工具保留前缀 .dt-。");
        string suffix = raw ? "" : unity ? "-UnityFS" : g.IsRgss ? "-RGSS" : "-Delta";
        var output = Path.Combine(stage,"out");
        {
            token.ThrowIfCancellationRequested();
            if (raw) {
                await Task.Run(() => CopyTree(g.Root,output,token,new byte[1024*1024]),token);
                if (ImportDelta(g))
                    await RunPython("rpg/delta.py",new { action="import-delta", root=output, engine=g.engine, entry=Path.GetFileName(g.exe) },token,stage);
            }
            else {
                object input = unity ? (object)new { root=g.Root, exe=Path.GetFileName(g.exe), dest=output, lzma=option%2==1, crunch=option>1 && g.kind=="原版", with_bundles=batch.WithBundles, preview=dry, quality=batch.Quality, threads=batch.Threads }
                    : new { root=g.Root, engine=g.engine, dest=output, rgssDelta=batch.RgssDelta, shared=batch.Shared, exe=Path.GetFileName(g.exe), level=batch.Level, workers=batch.Workers,
                            webp=batch.WebP, webp_method=batch.WebPMethod, webp_quality=batch.WebPQuality, audio=batch.Audio };
                await RunPython(unity ? "unity.py" : "rpg/delta.py", input,token,stage);
            }
            token.ThrowIfCancellationRequested();
            if (dry) return;
            var exe = Path.Combine(output, Path.GetFileName(g.exe));
            var marker = Path.Combine(output, Game.Marker);
            if ((raw ? ImportDelta(g) : !unity && batch.Shared) && File.Exists(marker)) {
                if (!Paths.Equals(LibraryEntry(output), marker) || Game.Read(marker).engine != g.engine || File.Exists(exe))
                    throw new IOException("无法验证公共运行库入口。");
            } else {
                if (!File.Exists(exe) || (!raw && (unity ? Game.Read(exe).kind!="UnityFS" : !Game.Read(exe).ProcessedRpg)))
                    throw new IOException("无法验证成品启动程序。");
                var manifest = Path.Combine(output, ".diffcut-entry");
                if (!Paths.Equals(LibraryEntry(output), exe) || !Paths.Equals(EntryPoint(output), exe))
                    File.WriteAllText(manifest, Path.GetFileName(exe), Encoding.UTF8);
            }
            if(before>0) {
                long after=await Task.Run(()=>CompressionRatio.TryMeasure(output,token),token);
                try { CompressionRatio.Save(output,before,after); }
                catch(IOException ex) { Append("未记录压缩率："+ex.Message); }
                catch(UnauthorizedAccessException ex) { Append("未记录压缩率："+ex.Message); }
            }
            var final = FreeDestination(originalName + suffix);
            token.ThrowIfCancellationRequested();
            Directory.Move(output, final);
            Append("已加入游戏库  " + Path.GetFileName(final));
        }
    }
    async Task RunPython(string script, object input, System.Threading.CancellationToken token=default(System.Threading.CancellationToken),string stage=null) {
        await RunWorker(script,input,Append,token,stage);
    }
    static async Task RunWorker(string script, object input, Action<string> log, System.Threading.CancellationToken token=default(System.Threading.CancellationToken),string stage=null) {
        var start=new ProcessStartInfo(Python, "-B -X utf8 -u " + script) { WorkingDirectory=Base, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true, RedirectStandardInput=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        start.EnvironmentVariables.Remove("PYTHONHOME"); start.EnvironmentVariables.Remove("PYTHONPATH");
        start.EnvironmentVariables.Remove("DIFFCUT_STAGE");
        if(stage!=null)start.EnvironmentVariables["DIFFCUT_STAGE"]=stage;
        token.ThrowIfCancellationRequested();
        using (var p = Process.Start(start))
        using (var group = stage==null ? null : new WorkerGroup(p))
        using (var registration = group==null ? default(System.Threading.CancellationTokenRegistration) : token.Register(group.Stop)) {
            var error = p.StandardError.ReadToEndAsync();
            using (var writer = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false))) await writer.WriteLineAsync(Json.Serialize(input));
            string line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null) if(log!=null)log(line);
            var message = await error;
            await Task.Run(() => p.WaitForExit());
            token.ThrowIfCancellationRequested();
            if (message.Length > 0 && log!=null) log(message.TrimEnd());
            if (p.ExitCode != 0) throw new IOException(message.Length>0?message.Trim():"处理失败。返回码 " + p.ExitCode);
        }
    }
    public async Task ProcessQueue(bool raw, bool all, bool dry = false) {
        if (busy) return;
        var chosen = jobs.SelectedItem as Game;
        var pending = all ? queue.ToArray() : chosen == null ? new Game[0] : new[] { chosen };
        if (pending.Length == 0) return;
        running=new System.Threading.CancellationTokenSource();
        var batch=new Batch(this,running.Token);
        busy = true; ShowSelection();
        try {
            foreach (var game in pending) {
                if(batch.Token.IsCancellationRequested)break;
                if (!raw && game.ExperimentalDelta) continue;
                Append("开始  " + game.name);
                try {
                    if (Linked(GameFolder) || !File.Exists(game.exe) || Linked(game.exe) || Linked(game.Root)) throw new IOException("找不到可用的游戏目录或文件。");
                    if (ContainsPath(game.Root, GameFolder) || ContainsPath(game.Root, RuntimeFolder) || ContainsPath(RuntimeFolder, game.Root))
                        throw new IOException("输入游戏不能包含库目录，也不能位于运行库内。请检查存储位置。");
                    var now = Game.Read(game.exe);
                    if (!raw && now.ExperimentalDelta) continue;
                    var supported=Supported(now,batch.WithBundles,batch.RgssDelta);
                    if (dry && !(supported && now.engine == "Unity")) continue;
                    if (!raw && supported && now.kind=="UnityFS" && batch.Codec>1)
                        Append("已有 UnityFS 主容器：保留原纹理编码，不再应用 Crunch。");
                    if ((raw || !supported) && ContainsPath(GameFolder, now.Root)) { Append("游戏已在内部目录。"); }
                    else await ProcessGame(now, raw || !supported, dry, batch);
                    if (!dry) { queue.Remove(game); jobs.Items.Remove(game); RefreshLibrary(); }
                } catch (Exception ex) {
                    if(batch.Token.IsCancellationRequested)break;
                    Append(game.name + "：" + ex.Message);
                }
            }
        } finally {
            if(batch.Token.IsCancellationRequested)Append("已中断。已完成的游戏保留，未完成任务仍在队列中。");
            running.Dispose();running=null;
            busy = false;
            if (jobs.Items.Count > 0 && jobs.SelectedIndex < 0) jobs.SelectedIndex = 0;
            ShowSelection();
        }
    }
    void RunQueue(bool raw, bool all, bool dry = false) { StartQueue(raw, all, dry); }
    internal const string DistributionWarning="严禁将裁剪后的RPG Maker游戏直接分发，必须使用导出游戏。\r\n请勿将有损压缩后的游戏进行分发。";
    async void StartQueue(bool raw, bool all, bool dry) {
        var targets=all ? queue : new List<Game> { jobs.SelectedItem as Game };
        if (!raw && !dry && codec.SelectedIndex > 1 && targets.Any(g=>g!=null && g.kind=="原版" && g.engine=="Unity")
            && MessageBox.Show(this, "Crunch 会有损重编码 Unity 纹理。继续？", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        if (!raw && !dry && targets.Any(g=>g!=null && Supported(g) && !g.IsRgss && g.engine!="Unity")) {
            var warning=(storage.webp==2 ? "图片：有损 WebP（质量 "+storage.webpQuality+"）。\r\n" : "")
                +(storage.audioEnabled ? "音频：Vorbis Q"+storage.audioQuality+(storage.audioQuality<=3 ? "，将尝试重编码中等码率音乐，可能听出音质下降。\r\n" : "，按源码率筛选。\r\n") : "");
            if(warning.Length>0)warning+="有损处理不可逆，完全还原也无法恢复原始画质或音质。\r\n";
            if (MessageBox.Show(this,DistributionWarning+"\r\n\r\n"+warning+"原游戏不变。继续处理？",
                Text,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
        }
        await ProcessQueue(raw, all, dry);
    }
    [STAThread] static int Main(string[] args) {
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
        if(args.Length!=0) {
            try { return LaunchFromCommandLine(args); }
            catch(Exception ex) {
                MessageBox.Show(ex.Message,"Diffcut Tool · 快捷启动",MessageBoxButtons.OK,MessageBoxIcon.Error);
                return 1;
            }
        }
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try { Application.Run(new Library()); return 0; }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Diffcut Tool", MessageBoxButtons.OK, MessageBoxIcon.Error); return 1; }
    }
}
