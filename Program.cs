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
[assembly: AssemblyProduct("Diffcut Tool")]
[assembly: AssemblyVersion("2.1.0.0")]
public class Game {
 public string exe,name,engine,kind;
 public string QueueLabel {get{return name+"   /   "+engine;}}
 public string Root {get{return Path.GetDirectoryName(exe);}}
 public bool Has(string x){return File.Exists(Path.Combine(Root,x));}
 public static Game Read(string path,string title=null){
  var g=new Game{exe=Path.GetFullPath(path),engine="Windows",kind="原版"};var d=g.Root;g.name=title??Path.GetFileName(d);
  var data=Path.GetFileNameWithoutExtension(path)+"_Data";
  if(Directory.Exists(Path.Combine(d,data))){g.engine="Unity";if(g.Has(data+"/data.unity3d"))g.kind="UnityFS";}
  else if(g.Has("js/rmmz_core.js")||g.Has("www/js/rmmz_core.js"))g.engine="MZ";
  else if(g.Has("www/js/rpg_core.js")||g.Has("js/rpg_core.js"))g.engine="MV";
  else if(g.Has("Game.rgss3a")||g.Has("System/RGSS300.dll"))g.engine="VX Ace";
  else if(g.Has("Game.rgssad")||g.Has("mkxp.conf"))g.engine="XP";
  if(g.engine=="MV"||g.engine=="MZ"){
   var core=g.engine=="MV"?"rpg_core.js":"rmmz_core.js";
   var js=g.Has("www/js/"+core)?"www/js/":"js/";
   if(g.Has(js+"cgt-index.json")&&g.Has(js+"cgt-delta.js"))g.kind="Delta";
   if(g.Shared)g.kind=g.kind=="Delta"?"Delta + 公共 NW.js":"公共 NW.js";
  }
  if(g.kind=="原版"&&(g.Has("Start-RVF.cmd")||g.Has("Audio.rvf")||g.Has("game.rvf")))g.kind="RVF";
  return g;
 }
 public const string Marker=".diffcut-nw";
 public bool Shared { get {return String.Equals(Path.GetFileName(exe),Marker,StringComparison.OrdinalIgnoreCase);} }
 public string RuntimeKey(){
  if(!Shared || new FileInfo(exe).Length>80 || (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0)throw new IOException("公共运行库标识无效。");
  var key=File.ReadAllText(exe).Trim();
  if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A(?:nwjs-(?:sdk-)?v[0-9]+\.[0-9]+\.[0-9]+-win-x64|nw-local-[a-f0-9]{64})\z"))throw new IOException("公共运行库标识无效。");
  return key;
 }
 public string Route(){if(Shared)return "公共 NW.js / "+RuntimeKey();if(kind!="RVF")return Path.GetFileName(exe);if(engine=="XP"&&Has("launch.py"))return "launch.py";return "Start-RVF.cmd";}
 public Process Launch(string verifiedKey=null){
  if(!File.Exists(exe))throw new IOException("找不到游戏程序，请重新添加。");var now=Read(exe);if(now.kind!=kind||now.engine!=engine)throw new IOException("游戏文件发生变动，请重新添加。");
  var p=new ProcessStartInfo(exe){WorkingDirectory=Root,UseShellExecute=false};
  p.EnvironmentVariables.Remove("DIFFCUT_NW_ROOT");
  if(Shared){
   if(verifiedKey!=RuntimeKey() || (engine!="MV" && engine!="MZ") || !Has("package.json") || Has("nw.dll"))throw new IOException("公共运行库或游戏入口未通过校验。");
   p.FileName=Path.Combine(Library.RuntimeFolder,verifiedKey,"nw.exe");
   p.EnvironmentVariables["DIFFCUT_NW_ROOT"]=Root;
  }
  if(kind=="Delta" || Shared){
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
  var child=Process.Start(p);if(p.RedirectStandardInput)child.StandardInput.Close();return child;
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
public class Library : Form {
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
    readonly CheckBox share = new CheckBox { Text = "MV/MZ 从游戏提取并共享 NW.js（测试）", Checked = true };
    readonly ComboBox codec = new ComboBox();
    readonly ProgressBar progress = new ProgressBar();
    readonly Timer refresh = new Timer { Interval = 900 };
    readonly Color bg = ColorTranslator.FromHtml("#10151F"), panel = ColorTranslator.FromHtml("#1B2331"),
        text = ColorTranslator.FromHtml("#EEF4FA"), dim = ColorTranslator.FromHtml("#A5B4C9"),
        accent = ColorTranslator.FromHtml("#63E5BD"), selected = ColorTranslator.FromHtml("#2A3549");
    Label count, title, detail, queueTitle;
    Button play, folder, compress, copy, discard, preview, restore;
    bool busy;

    public Library() {
        Text = "Diffcut Tool v" + UpdateCheck.Current;
        Icon = Icon.ExtractAssociatedIcon(Application.ExecutablePath);
        AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 10);
        BackColor = bg; ForeColor = text;
        ClientSize = new Size(1040, 700);
        FormBorderStyle = FormBorderStyle.FixedSingle;
        MaximizeBox = false; StartPosition = FormStartPosition.CenterScreen;
        DoubleBuffered = true;
        try {
            storage = StoragePaths.Load(); storage.Validate();
        } catch (Exception ex) {
            MessageBox.Show("存储目录不可用，请重新选择。\r\n" + ex.Message, Text);
            using (var dialog = new StorageDialog(new StoragePaths())) {
                if (dialog.ShowDialog() != DialogResult.OK) throw new IOException("未选择可用的存储目录。");
                storage = dialog.Result;
            }
        }
        Put(new PictureBox { Image = Icon.ToBitmap(), SizeMode = PictureBoxSizeMode.Zoom }, 30, 18, 42, 42);
        LabelAt("Diffcut Tool", 82, 16, 194, 48, 21, text);
        LabelAt("v" + UpdateCheck.Current, 277, 22, 88, 37, 11, dim);
        locations = ButtonAt("存储位置", 572, 22, 121, ChooseStorage);
        ButtonAt("打开游戏库", 708, 22, 142, OpenLibrary);
        ButtonAt("加入处理队列", 864, 22, 145, PickFolder, true);

        count = LabelAt("游戏库", 30, 90, 348, 35, 14, text);
        Put(search, 30, 135, 342, 30);
        search.BackColor = selected; search.ForeColor = text; search.BorderStyle = BorderStyle.FixedSingle;
        search.TextChanged += (s,e) => DrawLibrary();
        Put(list, 30, 177, 342, 488);
        list.IntegralHeight = false; list.BackColor = panel; list.ForeColor = text;
        list.SelectionMode = SelectionMode.One;
        list.DrawMode = DrawMode.OwnerDrawFixed; list.ItemHeight = 53; list.DrawItem += DrawGame;
        list.SelectedIndexChanged += (s,e) => { list.Invalidate(); ShowSelection(); };
        list.DoubleClick += (s,e) => { if (play.Enabled) Play(); };

        title = LabelAt("", 407, 87, 602, 40, 17, text);
        detail = LabelAt("", 408, 133, 598, 48, 10, dim);
        play = ButtonAt("启动游戏", 408, 197, 140, Play, true);
        folder = ButtonAt("打开游戏目录", 562, 197, 145, () => OpenFolder(((Game)list.SelectedItem).Root));

        restore = ButtonAt("恢复本地运行库", 722, 197, 154, RestoreRuntime);
        Put(share, 679, 253, 330, 32);
        share.ForeColor = accent;
        queueTitle = LabelAt("处理队列", 408, 254, 268, 32, 13, text);
        Put(jobs, 408, 292, 600, 118);
        jobs.IntegralHeight = false; jobs.BackColor = panel; jobs.ForeColor = text;
        jobs.DisplayMember = "QueueLabel";
        jobs.SelectedIndexChanged += (s,e) => ShowSelection();
        compress = ButtonAt("处理选中", 408, 424, 138, () => RunQueue(false, false), true);
        copy = ButtonAt("原样加入", 556, 424, 138, () => RunQueue(true, false));
        discard = ButtonAt("移出队列", 704, 424, 138, Discard);
        ButtonAt("处理全部", 852, 424, 156, () => RunQueue(false, true));
        Put(codec, 408, 475, 330, 29);
        codec.DropDownStyle = ComboBoxStyle.DropDownList;
        codec.Items.AddRange(new object[] { "Unity · LZ4HC", "Unity · LZMA", "Unity · LZ4HC + Crunch（有损）", "Unity · LZMA + Crunch（有损）" });
        codec.SelectedIndex = 0;
        preview = ButtonAt("预估体积", 748, 469, 120, () => RunQueue(false, false, true));
        Put(progress, 408, 514, 600, 5);
        Put(log, 408, 532, 600, 132);
        log.Multiline = true; log.ReadOnly = true; log.ScrollBars = ScrollBars.Vertical;
        log.BackColor = panel; log.ForeColor = dim; log.BorderStyle = BorderStyle.None;
        log.Text = "把游戏文件夹拖入窗口，选择处理或原样加入。\r\n";
        LogStorage();

        AllowDrop = true; list.AllowDrop = true; jobs.AllowDrop = true;
        foreach (var target in new Control[] { this, list, jobs }) {
            target.DragEnter += (s,e) => { if (e.Data.GetDataPresent(DataFormats.FileDrop)) e.Effect = DragDropEffects.Copy; };
            target.DragDrop += (s,e) => EnqueuePaths((string[])e.Data.GetData(DataFormats.FileDrop));
        }
        refresh.Tick += (s,e) => RefreshLibrary();
        Shown += async (s,e) => {
            RefreshLibrary(); refresh.Start();
            var token = update.Token;
            var latest = await Task.Run(() => UpdateCheck.CheckAsync(token));
            if (latest == null || token.IsCancellationRequested || IsDisposed || Disposing) return;
            ButtonAt("发现新版 v" + latest, 368, 22, 188, () =>
                Process.Start(new ProcessStartInfo(UpdateCheck.ReleasePage) { UseShellExecute = true }), true);
        };
        FormClosing += (s,e) => { if (busy) { e.Cancel = true; Error("请等当前队列操作完成后关闭。"); } };
        FormClosed += (s,e) => { update.Cancel(); update.Dispose(); refresh.Dispose(); };
        ShowSelection();
    }

    T Put<T>(T control, int x, int y, int w, int h) where T : Control {
        control.SetBounds(x, y, w, h); Controls.Add(control); return control;
    }
    Label LabelAt(string value, int x, int y, int w, int h, int size, Color color) {
        return Put(new Label { Text = value, AutoEllipsis = true, Font = new Font(Font.FontFamily, size), ForeColor = color,
            TextAlign = ContentAlignment.MiddleLeft }, x, y, w, h);
    }
    Button ButtonAt(string label, int x, int y, int w, Action action, bool primary = false) {
        var button = Put(new Button { Text = label, FlatStyle = FlatStyle.Flat, BackColor = primary ? accent : selected,
            ForeColor = primary ? bg : text, Cursor = Cursors.Hand }, x, y, w, 37);
        button.FlatAppearance.BorderSize = 0;
        button.Click += (s,e) => { try { action(); } catch (Exception ex) { Error(ex.Message); } };
        return button;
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
        var files = Directory.GetFiles(directory, "*.exe").Where(p => !Linked(p)).OrderBy(p => p, Paths).ToArray();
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
    public void RefreshLibrary() {
        var fresh = new List<Game>();
        try {
            Directory.CreateDirectory(GameFolder);
            if (Linked(GameFolder)) throw new IOException("游戏库必须是实际目录。");
            foreach (var dir in Directory.GetDirectories(GameFolder).OrderBy(p => p, Paths)) {
                try {
                    if (Path.GetFileName(dir).StartsWith(".dt-", StringComparison.OrdinalIgnoreCase) || Linked(dir)) continue;
                    var exe = LibraryEntry(dir);
                    if (exe != null) fresh.Add(Game.Read(exe));
                } catch (IOException) { } catch (UnauthorizedAccessException) { } catch (ArgumentException) { }
            }
        } catch (IOException) { return; } catch (UnauthorizedAccessException) { return; }
        if (fresh.Count == games.Count && fresh.Zip(games, (a,b) => Paths.Equals(a.exe,b.exe) && a.engine == b.engine && a.kind == b.kind).All(equal => equal)) return;
        games.Clear(); games.AddRange(fresh); DrawLibrary();
    }
    void DrawLibrary() {
        var active = list.SelectedItem as Game;
        list.BeginUpdate();
        try {
            list.Items.Clear();
            foreach (var g in games.Where(g => (g.name + " " + g.engine + " " + g.kind).IndexOf(search.Text, StringComparison.OrdinalIgnoreCase) >= 0)) list.Items.Add(g);
            if (list.Items.Count > 0) {
                var match = list.Items.Cast<Game>().FirstOrDefault(g => active != null && Paths.Equals(g.exe, active.exe));
                list.SelectedItem = match ?? (Game)list.Items[0];
            }
        } finally { list.EndUpdate(); }
        list.Invalidate(); ShowSelection();
    }
    void DrawGame(object sender, DrawItemEventArgs e) {
        if (e.Index < 0 || e.Index >= list.Items.Count) return;
        var game = (Game)list.Items[e.Index]; var r = e.Bounds;
        bool active = e.Index == list.SelectedIndex;
        using (var brush = new SolidBrush(active ? selected : panel)) e.Graphics.FillRectangle(brush, r);
        if (active) using (var brush = new SolidBrush(accent)) e.Graphics.FillRectangle(brush, r.X, r.Y + 3, 3, r.Height - 6);
        TextRenderer.DrawText(e.Graphics, game.name, Font, new Rectangle(r.X + 14, r.Y + 4, r.Width - 25, 24), text, TextFormatFlags.EndEllipsis | TextFormatFlags.NoPrefix);
        TextRenderer.DrawText(e.Graphics, game.engine + "   /   " + game.kind, Font, new Point(r.X + 14, r.Y + 29), active ? accent : dim);
    }
    void ShowSelection() {
        var g = list.SelectedItem as Game; var job = jobs.SelectedItem as Game;
        count.Text = "游戏库   " + (search.Text.Length == 0 ? games.Count.ToString() : list.Items.Count + " / " + games.Count);
        title.Text = g == null ? "游戏库" : g.name;
        detail.Text = g == null ? "将游戏放入当前游戏库，或从右侧处理队列加入。" : g.engine + "   /   " + g.kind + "\r\n启动入口   " + g.Route();
        restore.Visible = g != null && g.Shared && g.Has(".diffcut-nw.json");
        locations.Enabled = !busy && launching == 0;
        restore.Enabled = !busy && launching == 0;
        play.Enabled = !busy && launching == 0 && g != null;
        folder.Enabled = g != null;
        queueTitle.Text = "处理队列   " + queue.Count;
        compress.Enabled = copy.Enabled = discard.Enabled = !busy && job != null;
        codec.Visible = job != null && job.engine == "Unity" && Supported(job);
        share.Enabled = !busy;
        codec.Enabled = !busy; preview.Visible = codec.Visible; preview.Enabled = !busy;
    }
    void PickFolder() {
        using (var picker = new FolderBrowserDialog { Description = "选择游戏根目录", ShowNewFolderButton = false })
            if (picker.ShowDialog() == DialogResult.OK) EnqueuePaths(new[] { picker.SelectedPath });
    }
    void EnqueuePaths(IEnumerable<string> paths) {
        foreach (var path in paths) {
            try { Import(path); } catch (Exception ex) { Append(ex.Message); }
        }
    }
    public void Import(string path, string name = null) {
        var full = Path.GetFullPath(path);
        if (ContainsPath(full, GameFolder)) throw new IOException("请选择具体的游戏文件夹。");
        string exe = Directory.Exists(full) ? LibraryEntry(full) : full;
        if (exe == null || !exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe) || Linked(exe))
            throw new IOException("找不到游戏主程序：" + full + "。可以拖入游戏的 EXE 指定入口。");
        var game = Game.Read(exe, name);
        if (Linked(game.Root)) throw new IOException("请拖入实际游戏目录。");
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
    void ChooseStorage() {
        if (busy || launching != 0) return;
        using (var dialog = new StorageDialog(storage)) {
            if (dialog.ShowDialog(this) != DialogResult.OK) return;
            storage = dialog.Result;
        }
        search.Clear(); games.Clear(); DrawLibrary(); RefreshLibrary(); LogStorage();
    }
    void OpenLibrary() { Directory.CreateDirectory(GameFolder); OpenFolder(GameFolder); }
    static void OpenFolder(string path) { Process.Start("explorer.exe", "\"" + path + "\""); }
    async void RestoreRuntime() {
        var g = list.SelectedItem as Game;
        if (busy || g == null || !g.Shared) return;
        if (MessageBox.Show(this, "请先关闭该游戏。按清单恢复原运行程序和依赖？\r\n" + g.name + "\r\n保留图片差分、存档、公共库和追溯清单。", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        busy = true; ShowSelection();
        try {
            if (Linked(GameFolder) || Linked(g.Root) || Linked(g.exe)) throw new IOException("不能恢复到链接目录。");
            await RunPython("rpg/nw_runtime.py", new { root=g.Root, key=g.RuntimeKey(), rollback=true });
            RefreshLibrary();
        } catch (Exception ex) { Error(ex.Message); }
        finally { busy = false; ShowSelection(); }
    }
    async void Play() {
        var g = list.SelectedItem as Game;
        if (g == null || busy || launching != 0) return;
        launching++; ShowSelection();
        try {
            if (!Paths.Equals(Path.GetDirectoryName(g.Root), GameFolder.TrimEnd('\\')) || Linked(GameFolder) || Linked(g.Root) || Linked(g.exe))
                throw new IOException("游戏必须位于当前游戏库。");
            string key = null;
            if (g.Shared) {
                key = g.RuntimeKey();
                Append("校验公共运行库  " + key);
                await RunPython("rpg/nw_runtime.py", new { root=g.Root, key });
            }
            using (var p = g.Launch(key)) {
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
    static bool Supported(Game g) { return g.kind == "原版" && (g.engine == "MV" || g.engine == "MZ" || g.engine == "Unity"); }
    static string FreeDestination(string name) {
        var path = Path.Combine(GameFolder, name);
        for (int n = 2; Directory.Exists(path) || File.Exists(path); n++) path = Path.Combine(GameFolder, name + " (" + n + ")");
        return path;
    }
    static void CopyDirectory(string source, string dest) {
        if (Linked(source)) throw new IOException("不支持链接目录：" + source);
        Directory.CreateDirectory(dest);
        foreach (var file in Directory.GetFiles(source)) {
            if (Linked(file)) throw new IOException("不支持链接文件：" + file);
            File.Copy(file, Path.Combine(dest, Path.GetFileName(file)));
        }
        foreach (var dir in Directory.GetDirectories(source)) CopyDirectory(dir, Path.Combine(dest, Path.GetFileName(dir)));
    }
    async Task ProcessGame(Game g, bool raw, bool dry, int option) {
        bool unity = g.engine == "Unity";
        string originalName = Path.GetFileName(g.Root);
        if (originalName.StartsWith(".dt-", StringComparison.OrdinalIgnoreCase)) throw new IOException("目录名使用了工具保留前缀 .dt-。");
        string suffix = raw ? "" : unity ? "-UnityFS" : "-Delta";
        var stage = Path.Combine(GameFolder, ".dt-" + Guid.NewGuid().ToString("N"));
        // Keep partially written copies outside the scanned set until publication.
        Directory.CreateDirectory(stage);
        var output = Path.Combine(stage, originalName + suffix);
        try {
            if (raw) await Task.Run(() => CopyDirectory(g.Root, output));
            else {
                object input = unity ? (object)new { root=g.Root, exe=Path.GetFileName(g.exe), dest=output, lzma=option%2==1, crunch=option>1, preview=dry }
                    : new { root=g.Root, engine=g.engine, dest=output, shared=share.Checked, exe=Path.GetFileName(g.exe) };
                await RunPython(unity ? "unity.py" : "rpg/delta.py", input);
            }
            if (dry) return;
            var exe = Path.Combine(output, Path.GetFileName(g.exe));
            var marker = Path.Combine(output, Game.Marker);
            if (!raw && !unity && share.Checked && File.Exists(marker)) {
                if (!Paths.Equals(LibraryEntry(output), marker) || Game.Read(marker).engine != g.engine || File.Exists(exe))
                    throw new IOException("无法验证公共运行库入口。");
            } else {
                if (!File.Exists(exe) || (!raw && Game.Read(exe).kind != (unity ? "UnityFS" : "Delta")))
                    throw new IOException("无法验证成品启动程序。");
                var manifest = Path.Combine(output, ".diffcut-entry");
                if (!Paths.Equals(LibraryEntry(output), exe) || !Paths.Equals(EntryPoint(output), exe))
                    File.WriteAllText(manifest, Path.GetFileName(exe), Encoding.UTF8);
            }
            var final = FreeDestination(originalName + suffix);
            Directory.Move(output, final);
            Append("已加入游戏库  " + Path.GetFileName(final));
        } finally { Directory.Delete(stage, true); }
    }
    async Task RunPython(string script, object input) {
        var start=new ProcessStartInfo(Python, "-B -X utf8 -u " + script) { WorkingDirectory=Base, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true, RedirectStandardInput=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        start.EnvironmentVariables.Remove("PYTHONHOME"); start.EnvironmentVariables.Remove("PYTHONPATH");
        using (var p = Process.Start(start)) {
            var error = p.StandardError.ReadToEndAsync();
            using (var writer = new StreamWriter(p.StandardInput.BaseStream, new UTF8Encoding(false))) await writer.WriteLineAsync(Json.Serialize(input));
            string line;
            while ((line = await p.StandardOutput.ReadLineAsync()) != null) Append(line);
            var message = await error;
            await Task.Run(() => p.WaitForExit());
            if (message.Length > 0) Append(message.TrimEnd());
            if (p.ExitCode != 0) throw new IOException("处理失败。返回码 " + p.ExitCode);
        }
    }
    public async Task ProcessQueue(bool raw, bool all, bool dry = false) {
        if (busy) return;
        var chosen = jobs.SelectedItem as Game;
        var pending = all ? queue.ToArray() : chosen == null ? new Game[0] : new[] { chosen };
        if (pending.Length == 0) return;
        int option = codec.SelectedIndex;
        busy = true; ShowSelection(); progress.Style = ProgressBarStyle.Marquee;
        try {
            foreach (var game in pending) {
                Append("开始  " + game.name);
                try {
                    if (Linked(GameFolder) || !File.Exists(game.exe) || Linked(game.exe) || Linked(game.Root)) throw new IOException("找不到可用的游戏目录或文件。");
                    if (ContainsPath(game.Root, GameFolder) || ContainsPath(game.Root, RuntimeFolder) || ContainsPath(RuntimeFolder, game.Root))
                        throw new IOException("输入游戏不能包含库目录，也不能位于运行库内。请检查存储位置。");
                    var now = Game.Read(game.exe);
                    if (dry && !(Supported(now) && now.engine == "Unity")) continue;
                    if (raw && ContainsPath(GameFolder, now.Root)) { Append("游戏已在内部目录。"); }
                    else await ProcessGame(now, raw || !Supported(now), dry, option);
                    if (!dry) { queue.Remove(game); jobs.Items.Remove(game); RefreshLibrary(); }
                } catch (Exception ex) { Append(game.name + "：" + ex.Message); }
            }
        } finally {
            busy = false; progress.Style = ProgressBarStyle.Continuous;
            if (jobs.Items.Count > 0 && jobs.SelectedIndex < 0) jobs.SelectedIndex = 0;
            ShowSelection();
        }
    }
    void RunQueue(bool raw, bool all, bool dry = false) { StartQueue(raw, all, dry); }
    async void StartQueue(bool raw, bool all, bool dry) {
        if (!raw && !dry && codec.SelectedIndex > 1 && (all ? queue.Any(g => g.engine == "Unity" && Supported(g)) : codec.Visible)
            && MessageBox.Show(this, "Crunch 会有损重编码 Unity 纹理。继续？", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        await ProcessQueue(raw, all, dry);
    }
    [STAThread] static void Main() {
        Application.EnableVisualStyles(); Application.SetCompatibleTextRenderingDefault(false);
        try { Application.Run(new Library()); }
        catch (Exception ex) { MessageBox.Show(ex.Message, "Diffcut Tool", MessageBoxButtons.OK, MessageBoxIcon.Error); }
    }
}
