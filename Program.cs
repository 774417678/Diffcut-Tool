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
[assembly: AssemblyVersion("3.2.0.0")]
[assembly: AssemblyFileVersion("3.2.0.0")]
[assembly: AssemblyInformationalVersion("3.2")]
public class Game {
 public string exe,name,engine,kind;
 public long OriginalBytes {get;private set;}
 public long PackedBytes {get;private set;}
 public double? Ratio {get{return OriginalBytes>0 ? (double?)PackedBytes/OriginalBytes*100 : null;}}
 internal bool NtfsEnabled;
 internal string UnityCodec;
 internal long UnityStamp;
 internal bool UnityPacked {get{return kind=="UnityFS" || kind=="Unity Delta";}}
 internal string DisplayKind {get{
  if(NtfsEnabled)return kind+" · NTFS";
  if(!UnityPacked)return kind;
  if(String.IsNullOrEmpty(UnityCodec))return kind=="Unity Delta"?"图片差分":"已打包";
  return UnityCodec+(kind=="Unity Delta"?" · 差分":"");
 }}
 internal string DisplayName {get{
  if(String.IsNullOrEmpty(UnityCodec) || name!=Path.GetFileName(Root))return name;
  // Leave the on-disk folder and user-defined titles alone.
  return System.Text.RegularExpressions.Regex.Replace(name,@"-Unity(FS|-Delta)(?=( \(\d+\))?$)",
      "-"+UnityCodec+(kind=="Unity Delta"?"-Delta":""),System.Text.RegularExpressions.RegexOptions.IgnoreCase);
 }}
 internal static string WithoutPackSuffix(string value) {
  return System.Text.RegularExpressions.Regex.Replace(value,@"-(UnityFS|Unity-Delta|(?:LZMA|LZ4HC|LZ4)(?:-Delta)?)(?=( \(\d+\))?$)","",System.Text.RegularExpressions.RegexOptions.IgnoreCase);
 }
 internal string Title {get{
  if(!UnityPacked || name!=Path.GetFileName(Root))return name;
  var title=WithoutPackSuffix(name);
  return String.IsNullOrWhiteSpace(title)?name:title;
 }}
 public string QueueLabel {get{return Title+"   /   "+engine;}}
 public string Root {get{return Path.GetDirectoryName(exe);}}
 public bool Has(string x){return File.Exists(Path.Combine(Root,x));}
 // Quick library fingerprint only. The worker validates the whole directory before extraction.
 static bool IsStandardGodotHeader(BinaryReader f, long end) {
  // end is the logical archive end (file length or official footer boundary).
  long startPos=f.BaseStream.Position;
  if(startPos<0 || end-startPos<104)return false;
  if(f.ReadUInt32()!=0x43504447u)return false; // GDPC
  uint version=f.ReadUInt32(), major=f.ReadUInt32();
  f.ReadUInt32(); // minor
  f.ReadUInt32(); // patch
  uint flags=f.ReadUInt32();
  ulong fileBase=f.ReadUInt64(), dirOffset=f.ReadUInt64();
  if((version!=3 && version!=4) || major!=4)return false;
  if((flags & ~3u)!=0)return false; // PACK_DIR_ENCRYPTED | PACK_REL_FILEBASE
  ulong length=(ulong)(end-startPos);
  if(length<104 || fileBase<104 || fileBase>length)return false;
  if(dirOffset<fileBase || dirOffset>length-4)return false;
  return true;
 }
 internal static bool IsGodot(string exe) {
  try {
   // A sibling PCK takes precedence: this is a normal standalone game and the
   // executable should stay in the queue as before.
   var pack=Path.ChangeExtension(exe,".pck");
   if(File.Exists(pack) && (File.GetAttributes(pack)&FileAttributes.ReparsePoint)==0) {
    using(var f=new BinaryReader(File.Open(pack,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))) {
     long end=f.BaseStream.Length;
     if(end>=104 && f.ReadUInt32()==0x43504447u) {
      f.BaseStream.Position=0;
      if(IsStandardGodotHeader(f,end))return true;
     }
    }
   }
   // Embedded EXE: official footer [u64 pck_size]["GDPC"], or a PE pck
   // section (without a footer for custom embedders).  Only claim the EXE when
   // an actual standard archive header is found, so ordinary games stay normal.
   var self=new FileInfo(exe);
   if(!self.Exists || self.Length<104 || (self.Attributes&FileAttributes.ReparsePoint)!=0)return false;
   using(var f=new BinaryReader(File.Open(exe,FileMode.Open,FileAccess.Read,FileShare.ReadWrite))) {
    long total=f.BaseStream.Length;
    if(total>=116) {
     f.BaseStream.Position=total-4;
     if(f.ReadUInt32()==0x43504447u) {
      f.BaseStream.Position=total-12;
      ulong size=f.ReadUInt64();
      if(size>=104 && size<=(ulong)(total-12)) {
       long archiveEnd=total-12, archiveStart=archiveEnd-(long)size;
       if(archiveStart>=0) {
        f.BaseStream.Position=archiveStart;
        if(IsStandardGodotHeader(f,archiveEnd))return true;
       }
      }
     }
    }
    if(total>=0x40) {
     f.BaseStream.Position=0;
     if(f.ReadUInt16()==0x5a4d) {
      f.BaseStream.Position=0x3c;
      uint pe=f.ReadUInt32();
      if((long)pe+24<=total) {
       f.BaseStream.Position=pe;
       if(f.ReadUInt32()==0x00004550u) {
        f.BaseStream.Position=pe+6;
        int sections=f.ReadUInt16();
        f.BaseStream.Position=pe+20;
        int optSize=f.ReadUInt16();
        long table=(long)pe+24+optSize;
        for(int i=0;i<Math.Min(sections,96);i++) {
         long at=table+(long)i*40;
         if(at+40>total)break;
         f.BaseStream.Position=at;
         var name=f.ReadBytes(8);
         string nm=Encoding.ASCII.GetString(name).TrimEnd('\0');
         f.BaseStream.Position=at+8;
         f.ReadUInt32();f.ReadUInt32();
         uint rawSize=f.ReadUInt32(), rawPtr=f.ReadUInt32();
         if(nm!="pck" || rawPtr==0 || rawPtr>=total)continue;
         long sectionEnd=Math.Min(total,(long)rawPtr+rawSize);
         for(int delta=0;delta<8;delta++) {
          long pos=(long)rawPtr+delta;
          if(pos+104>sectionEnd)break;
          f.BaseStream.Position=pos;
          if(IsStandardGodotHeader(f,sectionEnd))return true;
         }
        }
       }
      }
     }
    }
   }
  } catch(IOException) {} catch(UnauthorizedAccessException) {} catch(ArgumentException) {} catch(OverflowException) {}
  return false;
 }
 static bool IsKiri(string root) {
  try {
   if(!Directory.Exists(root))return false;
   var sig=new byte[]{88,80,51,13,10,32,10,26,139,103,1};
   foreach(var p in Directory.EnumerateFiles(root,"*.xp3")) {
    if((File.GetAttributes(p)&FileAttributes.ReparsePoint)!=0)continue;
    using(var f=new BinaryReader(File.Open(p,FileMode.Open,FileAccess.Read,FileShare.ReadWrite)))
     if(f.ReadBytes(sig.Length).SequenceEqual(sig))return true;
   }
  } catch(IOException){} catch(UnauthorizedAccessException){}
  return false;
 }
 public static Game Read(string path,string title=null){
  var g=new Game{exe=Path.GetFullPath(path),engine="Windows",kind="原版"};var d=g.Root;g.name=title??Path.GetFileName(d);
  var data=Path.GetFileNameWithoutExtension(path)+"_Data";
  if(Directory.Exists(Path.Combine(d,".diffcut-unity",data))){g.engine="Unity";g.kind="Unity Delta";}
  else if(Directory.Exists(Path.Combine(d,data))){g.engine="Unity";if(g.Has(data+"/data.unity3d"))g.kind="UnityFS";}
  else if(g.Has("js/rmmz_core.js")||g.Has("www/js/rmmz_core.js"))g.engine="MZ";
  else if(g.Has("www/js/rpg_core.js")||g.Has("js/rpg_core.js"))g.engine="MV";
  else if(g.Has(".diffcut-rgss/index.json")){
   g.kind="RGSS";
   var tag=Path.Combine(d,".diffcut-rgss/engine.txt");
   try { if(File.Exists(tag) && new FileInfo(tag).Length<=16)g.engine=File.ReadAllText(tag).Trim(); } catch(IOException) {} catch(UnauthorizedAccessException) {}
   if(!g.IsRgss)g.engine="RGSS";
  }
  else if(g.Has(".diffcut-kiri/index.json")){g.engine="Kirikiri";g.kind="Kiri LZ4";}
  else if(g.Has("Game.rgss2a")||g.Has("RGSS202E.dll")||g.Has("Data/Scripts.rvdata"))g.engine="VX";
  else if(g.Has("Game.rgss3a")||g.Has("System/RGSS300.dll")||g.Has("System/RGSS301.dll")||g.Has("RGSS301.dll")||g.Has("Data/Scripts.rvdata2"))g.engine="VX Ace";
  else if(g.Has("Game.rgssad")||g.Has("mkxp.conf")||g.Has("Data/Scripts.rxdata"))g.engine="XP";
  else if(IsKiri(d))g.engine="Kirikiri";
  else if(IsGodot(g.exe)){g.engine="Godot";if(g.Has(".diffcut-godot.json"))g.kind="PCK 裁剪";}
  if(g.engine=="MV"||g.engine=="MZ"){
   var core=g.engine=="MV"?"rpg_core.js":"rmmz_core.js";
   var js=g.Has("www/js/"+core)?"www/js/":"js/";
   if(g.Has(js+"cgt-index.json")&&(g.Has(js+"cgt-delta.js") || g.ExternalLoader))g.kind="Delta";
   if(g.Has(js+"cgt-webp.json"))g.kind=g.kind=="Delta"?"Delta + WebP":"WebP";
   if(g.Has(js+"cgt-image.json") && g.kind=="原版")g.kind="PNG";
   if(g.Has(js+"cgt-video.json"))g.kind=g.kind=="原版"?"视频":g.kind+" + 视频";
   if(g.Has(js+"cgt-audio.json"))g.kind=g.kind=="原版"?"音频":g.kind+" + 音频";
   if(g.ExternalLoader)g.kind="DCTool 裁剪版";
   if(g.Shared)g.kind=g.kind=="原版"?"公共 NW.js":g.kind+" + 公共 NW.js";
  }
  if(g.kind=="原版"&&(g.Has("Start-RVF.cmd")||g.Has("Audio.rvf")||g.Has("game.rvf")))g.kind="RVF";
  if(g.UnityPacked){
   var archive=g.kind=="Unity Delta"?Path.Combine(d,".diffcut-unity",data,"data.unity3d.dcu"):Path.Combine(d,data,"data.unity3d");
   g.UnityStamp=File.GetLastWriteTimeUtc(File.Exists(archive)?archive:Path.GetDirectoryName(archive)).Ticks;
  }
  long before,after;
  CompressionRatio.Read(d,out before,out after);
  g.OriginalBytes=before;g.PackedBytes=after;
  g.NtfsEnabled=g.kind=="原版" && File.Exists(g.exe) && (File.GetAttributes(g.exe)&FileAttributes.Compressed)!=0;
  return g;
 }
 public const string Marker=".diffcut-nw";
 public bool SharedGodot {get{return engine=="Godot" && Has(".diffcut-godot-runtime");}}
 public bool ExternalLoader {get{return (engine=="MV" || engine=="MZ") && Has(".diffcut-loader");}}
 public bool HasDelta {get{return Has("js/cgt-index.json") || Has("www/js/cgt-index.json");}}
 public bool UsesDeltaLoader {get{return (engine=="MV" || engine=="MZ") && HasDelta && (ExternalLoader || kind.StartsWith("Delta",StringComparison.Ordinal));}}
 public bool ExperimentalDelta {get{return engine=="XP" || engine=="VX Ace";}}
 public bool IsRgss {get{return engine=="XP" || engine=="VX" || engine=="VX Ace";}}
 public bool ProcessedRpg {get{return kind=="RGSS" || kind=="PNG" || ExternalLoader || kind=="Delta" || kind=="Delta + WebP" || kind=="WebP" || kind=="视频" || kind.EndsWith(" + 视频",StringComparison.Ordinal) || kind=="音频" || kind.EndsWith(" + 音频",StringComparison.Ordinal);}}
 public bool Shared { get {return String.Equals(Path.GetFileName(exe),Marker,StringComparison.OrdinalIgnoreCase);} }
 public string RuntimeKey(){
  if(!Shared || new FileInfo(exe).Length>80 || (File.GetAttributes(exe)&FileAttributes.ReparsePoint)!=0)throw new IOException("公共运行库标识无效。");
  var key=File.ReadAllText(exe).Trim();
  if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A(?:nwjs-(?:sdk-)?v[0-9]+\.[0-9]+\.[0-9]+-win-x64|nw-local-[a-f0-9]{64})\z"))throw new IOException("公共运行库标识无效。");
  return key;
 }
 public string Route(){if(Shared)return "公共 NW.js / "+RuntimeKey();if(kind!="RVF")return Path.GetFileName(exe);if(engine=="XP"&&Has("launch.py"))return "launch.py";return "Start-RVF.cmd";}
 public bool UsesWebPCompensation {get{return engine=="MV" && (UsesDeltaLoader || (Has("www/js/cgt-webp.json") && Has("www/js/cgt-delta.js")));}}
 public Process Launch(string verifiedKey=null,int deltaWorkers=StoragePaths.DefaultDeltaWorkers,bool deltaDirect=false,bool webpCompensation=false,bool deltaReuse=true){
  var p=LaunchInfo(verifiedKey,deltaWorkers,deltaDirect,webpCompensation,deltaReuse);
  var child=Process.Start(p);if(p.RedirectStandardInput)child.StandardInput.Close();return child;
 }
 internal ProcessStartInfo LaunchInfo(string verifiedKey,int deltaWorkers,bool deltaDirect=false,bool webpCompensation=false,bool deltaReuse=true){
  if(!File.Exists(exe))throw new IOException("找不到游戏程序，请重新添加。");var now=Read(exe);if(now.kind!=kind||now.engine!=engine)throw new IOException("游戏文件发生变动，请重新添加。");
  var p=new ProcessStartInfo(exe){WorkingDirectory=Root,UseShellExecute=false};
  p.EnvironmentVariables.Remove("DIFFCUT_NW_ROOT");
  p.EnvironmentVariables.Remove("DIFFCUT_RPG_HOME");
  p.EnvironmentVariables.Remove("DCTOOL_DELTA_REUSE");
  p.EnvironmentVariables.Remove("DCTOOL_DELTA_DIRECT");
  p.EnvironmentVariables.Remove("DCTOOL_WEBP_COMPENSATION");
  if(webpCompensation && UsesWebPCompensation)p.EnvironmentVariables["DCTOOL_WEBP_COMPENSATION"]="1";
  p.EnvironmentVariables.Remove("DCTOOL_PNG_HOME");
  p.EnvironmentVariables.Remove("DCTOOL_PNG_NATIVE");
  if(UsesDeltaLoader){
   p.EnvironmentVariables["DCTOOL_DELTA_REUSE"]=deltaReuse?"1":"0";
   var codecHome=Path.Combine(Library.Base,"rpg");
   if(File.Exists(Path.Combine(codecHome,"cgt-png","cgt-png-ia32.node")) || File.Exists(Path.Combine(codecHome,"cgt-png-native.node")) || File.Exists(Path.Combine(codecHome,"cgt-png","cgt-png-native.node")))p.EnvironmentVariables["DCTOOL_PNG_HOME"]=codecHome;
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
  if(SharedGodot){
   p.FileName=Library.Python;p.WorkingDirectory=Library.Base;p.CreateNoWindow=true;
   p.Arguments="-B -X utf8 rpg/godot_shared.py --play";
   p.EnvironmentVariables.Remove("PYTHONHOME");p.EnvironmentVariables.Remove("PYTHONPATH");
   p.EnvironmentVariables["DCT_GODOT_ENTRY"]=exe;
  }
  if(kind=="Unity Delta"){
   p.FileName=Library.Python;
   p.WorkingDirectory=Library.Base;
   p.Arguments="-I -B -X utf8 unity.py --play";
   p.EnvironmentVariables["DCT_UNITY_ENTRY"]=exe;
   p.CreateNoWindow=true;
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
    public static readonly string Base = LanHost.AppRoot;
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
    readonly GameList list = new GameList();
    readonly ListBox jobs = new ListBox();
    readonly TextBox search = new TextBox(), log = new TextBox();
    readonly System.Threading.CancellationTokenSource update = new System.Threading.CancellationTokenSource();
    readonly CheckBox share = new CheckBox { Text = "共享 NW.js", BackColor=Color.Transparent, Cursor=Cursors.Hand };
    readonly Pick codec = new Pick(Presets.Unity), rpg = new Pick(Presets.Rpg);
    readonly ProgressBar progress = new ProgressBar { MarqueeAnimationSpeed=28 };
    readonly Timer refresh = new Timer { Interval = 900 };
    Button play, folder, repack, enableCompression, compress, copy, discard, preview, restore, runAll, translation;
    bool busy;

    LanBubble lanBubble;
    public Library() : this(true) {}
    internal Library(bool checkStartup) {
        Text = "Diffcut Tool v" + UpdateCheck.Display + " · BlueBox 图像分类 Ctrl+Shift+B";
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
            using (var dialog = new SettingsDialog(storage)) {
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
        ObserveSize();
        refresh.Tick += (s,e) => { ApplyTheme(false); RefreshInBackground(); OfferStartupNotice(); OfferEmbeddedLoaderUpdate(); };
        Shown += async (s,e) => {
            ApplyTheme(true); RefreshLibrary(); refresh.Start(); SyncAgent();
            try { lanBubble=new LanBubble(this,()=>ink); } catch(Exception ex) {Append("局域网发现不可用："+ex.Message);}
            CheckEmbeddedLoaders();
            if(checkStartup)await CheckStartupAsync();
        };
        FormClosing += (s,e) => { if (busy) { e.Cancel = true; Error(running!=null?"请先点「中断处理」，待清理完成后关闭。":"请等当前游戏维护完成后关闭。"); } };
        FormClosed += (s,e) => { if(lanBubble!=null)lanBubble.Dispose(); update.Cancel(); update.Dispose(); refresh.Dispose(); };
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
        if(lanBubble!=null)lanBubble.Observe(message);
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
            ?? files.FirstOrDefault(p => Game.IsGodot(p))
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
        if(scanning || IsDisposed || compressingFiles)return;
        scanning=true;
        int version=scanVersion;
        string root=GameFolder;
        try {
            var fresh=await Task.Run(()=>ScanLibrary(root));
            if(!IsDisposed && !compressingFiles && version==scanVersion && Paths.Equals(root,GameFolder))ApplyScan(fresh);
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
        if (fresh.Count == games.Count && fresh.Zip(games, (a,b) => Paths.Equals(a.exe,b.exe) && a.name == b.name && a.engine == b.engine && a.kind == b.kind && a.NtfsEnabled == b.NtfsEnabled && a.UnityStamp == b.UnityStamp && a.OriginalBytes == b.OriginalBytes && a.PackedBytes == b.PackedBytes).All(equal => equal)) return;
        var previous=games.Where(g=>g.UnityPacked).ToDictionary(g=>g.exe,Paths);
        foreach(var game in fresh.Where(g=>g.UnityPacked)) {
            Game old;
            if(previous.TryGetValue(game.exe,out old) && old.kind==game.kind && old.UnityStamp==game.UnityStamp)
                game.UnityCodec=old.UnityCodec;
        }
        games.Clear(); games.AddRange(fresh); TrimArt(); DrawLibrary();
        LoadUnityCodecs(fresh.Where(g=>g.UnityPacked && g.UnityCodec==null).ToArray());
    }
    static async Task<string[]> ReadUnityCodecs(string[] entries,System.Threading.CancellationToken token) {
        string response=null;
        await RunWorker("unity.py",new {action="unity-codecs",entries},line=>response=line,token);
        return response==null?null:Json.Deserialize<string[]>(response);
    }
    // Batch new/changed archives in one background worker, outside paint and the scan timer.
    async void LoadUnityCodecs(Game[] pending) {
        if(pending.Length==0 || !File.Exists(Python))return;
        var token=update.Token;
        try {
            var labels=await ReadUnityCodecs(pending.Select(g=>g.exe).ToArray(),token);
            if(token.IsCancellationRequested || IsDisposed || !games.Contains(pending[0]))return;
            if(labels==null || labels.Length!=pending.Length)return;
            for(int i=0;i<labels.Length;i++)pending[i].UnityCodec=labels[i]??"";
            if(search.TextLength>0)DrawLibrary();
            else {list.Invalidate();Invalidate(new Rectangle(356,78,700,208));}
        } catch(OperationCanceledException) {}
        catch(Exception ex) {if(!IsDisposed)Append("读取 Unity 编码失败："+ex.Message);}
    }
    void DrawLibrary() {
        var active = new HashSet<string>(SelectedGames().Select(x=>x.exe),Paths);
        var top=list.TopIndex;
        changingSelection=true;
        list.BeginUpdate();
        try {
            list.Items.Clear();
            foreach (var g in games.Where(MatchesSearch)) list.Items.Add(g);
            if (list.Items.Count > 0) {
                for(int i=0;i<list.Items.Count;i++)
                    if(active.Contains(((Game)list.Items[i]).exe))list.SetSelected(i,true);
                if(list.SelectedIndices.Count==0)list.SetSelected(0,true);
                else if(top>=0)list.TopIndex=Math.Min(top,list.Items.Count-1);
            }
        } finally { list.EndUpdate();changingSelection=false; }
        list.Invalidate(); ShowSelection();
    }
    void ShowSelection() {
        bool multi=list.SelectedIndices.Count>1;
        var g = multi?null:list.SelectedItem as Game; var job = jobs.SelectedItem as Game;
        selectAll.Visible=invertSelection.Visible=bulkExport.Visible=bulkDelete.Visible=multi;
        sendDevice.Visible=multi||g!=null;
        sendDevice.Bounds=multi?new Rectangle(663,218,130,44):new Rectangle(754,103,112,32);
        sendDevice.Enabled=bulkExport.Enabled=bulkDelete.Enabled=!busy && launching==0;
        list.Visible = list.Items.Count != 0;
        jobs.Visible = queue.Count != 0;
        progress.Visible=busy;
        runAll.Enabled = !busy && queue.Any(CanProcess);
        restore.Visible = g != null && g.Shared && g.Has(".diffcut-nw.json");
        locations.Enabled = true;
        stop.Visible=running!=null;
        stop.Enabled=running!=null && !running.IsCancellationRequested;
        if(stop.Enabled)stop.Text="中断处理";
        renameGame.Visible=editArt.Visible=g!=null;
        translation.Visible=g!=null && (g.engine=="MV" || g.engine=="MZ") && g.kind!="RVF";
        export.Visible=shortcut.Visible=g!=null;
        repack.Visible=g!=null && g.UnityPacked;
        enableCompression.Visible=g!=null && CanEnableCompression(g);
        diskButton.Visible=g!=null;
        diskButton.Enabled=enableCompression.Enabled=repack.Enabled=export.Enabled=shortcut.Enabled=translation.Enabled=restore.Enabled = !busy && launching == 0;
        play.Enabled = !restoring && launching == 0 && g != null;
        folder.Enabled = g != null;
        play.Visible = folder.Visible = g != null;
        welcome.Visible = list.Items.Count==0;
        compress.Visible = copy.Visible = discard.Visible = runAll.Visible = queue.Count > 0;
        discard.Visible=queue.Count>0 && running==null;
        compress.Enabled = copy.Enabled = discard.Enabled = !busy && job != null;
        if (job!=null && !CanProcess(job)) compress.Enabled=false;
        bool canUnity=job!=null && job.engine=="Unity" && PlanFor(job).Engine;
        unityDiff.Visible=job!=null && job.engine=="Unity" && (job.kind=="原版" || job.kind=="UnityFS");
        codec.Visible=canUnity;preview.Visible=canUnity && !unityDiff.Checked;
        rpg.Visible=share.Visible=job!=null && (job.engine=="MV" || job.engine=="MZ") && PlanFor(job).Engine;
        share.Enabled=rpg.Enabled=codec.Enabled=preview.Enabled=unityDiff.Enabled=!busy;
        ShowGameSize(g);
        Invalidate();
    }
    void PickFolder() {
        string path=PickGameSource();
        if(path!=null)EnqueuePaths(new[] {path});
    }
    string PickGameSource() {
        using (var picker = new FolderBrowserDialog { Description = "选择游戏根目录", ShowNewFolderButton = false })
            return picker.ShowDialog(this)==DialogResult.OK?picker.SelectedPath:null;
    }
    async Task ExportGodotMedia(string path,StoragePaths profile,bool audio,bool video,bool native) {
        using(var picker=new FolderBrowserDialog {Description="选择 Godot 压缩副本的输出目录",ShowNewFolderButton=true}) {
            if(picker.ShowDialog(this)!=DialogResult.OK)return;
            var folder=Path.GetFullPath(picker.SelectedPath);
            if(Linked(folder) || ContainsPath(Base.TrimEnd(Path.DirectorySeparatorChar),folder) || ContainsPath(GameFolder,folder) || ContainsPath(RuntimeFolder,folder) || ContainsPath(Path.GetDirectoryName(path),folder))
                throw new IOException("请选择游戏、工具和库目录之外的普通目录。");
            var dest=Path.Combine(folder,Path.GetFileNameWithoutExtension(path)+(native?(video?"-Media.pck":"-MP3.pck"):audio?(video?"-Media":"-Opus"):profile.godotVideo=="av1"?"-AV1":"-Theora.pck"));
            var cfg=new Dictionary<string,object> {{"action",audio?(video?"compress-configured-media":"compress-configured-audio"):"compress-configured-video"},{"path",path},{"dest",dest},{"progress",true}};
            if(native){
                cfg["action"]="compact";cfg["webp"]=false;cfg["deduplicate"]=false;cfg["mp3_opus"]=true;
                cfg["workers"]=profile.godotWorkers;cfg["video_mode"]=video?"inter":"keep";
                new GodotMedia(profile).Apply(cfg);
            } else if(video)cfg["all_ogv"]=true;
            ApplyGodotSettings(cfg,profile);
            string phase="";int shown=0;int count=0;long saved=0;
            Append((native?"Godot 原生 MP3 媒体副本 · ":audio?(video?"Godot 音视频压缩 · ":"Godot 配音压缩 · "):"Godot 视频压缩 · ")+Path.GetFileName(path));
            await RunWorker(native?"rpg/godot_lab.py":"rpg/godot_pck.py",cfg,line=>{
                if(!line.StartsWith("{")){Append(line);return;}
                var result=Json.Deserialize<Dictionary<string,object>>(line);
                if(!result.ContainsKey("event")) {
                    if(native){
                        if(!result.ContainsKey("native_mp3") || Convert.ToInt32(result["files"])!=Convert.ToInt32(result["verified"])
                            || new FileInfo(dest).Length!=Convert.ToInt64(result["after"]))throw new IOException("Godot 原生媒体副本复核失败。");
                        count=Convert.ToInt32(result["native_mp3"])+Convert.ToInt32(result["videos"]);
                        foreach(var reason in (System.Collections.IEnumerable)result["notes"])Append("Godot · "+reason);
                    } else count=Convert.ToInt32(result["count"]);
                    if(result.ContainsKey("voices"))Append("Godot · 采用配音 "+result["voices"]+" 段，跳过 "+result["skipped_voices"]+" 段，采用视频 "+result["videos"]+" 段。");
                    if(result.ContainsKey("saved"))saved=Convert.ToInt64(result["saved"]);
                    else if(result.ContainsKey("before") && result.ContainsKey("after"))saved=Convert.ToInt64(result["before"])-Convert.ToInt64(result["after"]);
                    return;
                }
                var now=Convert.ToString(result["phase"]);
                if(phase!=now){phase=now;shown=0;}
                int done=Convert.ToInt32(result["completed"]), total=Convert.ToInt32(result["total"]);
                int percent=100*done/Math.Max(1,total);
                if(percent>=shown+5 || done==total){shown=percent;Append("Godot · "+(phase=="verify"?"复核":phase=="opus"?"配音":"视频")+" · "+done+" / "+total);}
            });
            if(count==0)Append(native?"无符合条件的媒体，已生成保留原编码的副本："+dest:"没有符合压缩条件的媒体，未生成新包。");
            else Append("Godot 已回封 "+count+" 段 · PCK 节省 "+(saved/1048576.0).ToString("N2")+" MiB · "+dest);
        }
    }
    async Task ExtractArchive(string full,bool godot) {
        var script=godot?"rpg/godot_pck.py":"rpg/kirikiri.py";
        if(busy || launching!=0)throw new IOException("请先等待当前任务完成。");
        if(Linked(full))throw new IOException("不能读取链接文件。");
        busy=true;ShowSelection();
        try {
            bool isExe=Paths.Equals(Path.GetExtension(full),".exe");
            string result=null;
            object probeConfig=godot ? (isExe ? (object)new {action="probe",path=full,exe=full} : (object)new {action="probe",path=full})
                                         : (object)new {action="probe",path=full};
            await RunWorker(script,probeConfig,line=>result=line);
            var info=Json.Deserialize<Dictionary<string,object>>(result);
            string status=info.ContainsKey("status") ? Convert.ToString(info["status"]) : "";
            string title=Path.GetFileName(full)+" · "+info["files"]+" 项";
            if(!"standard".Equals(status) && !"bluebox".Equals(status)) {
                string reason="";
                var bridge=info.ContainsKey("bluebox") ? info["bluebox"] as Dictionary<string,object> : null;
                if(bridge!=null && bridge.ContainsKey("error") && !String.IsNullOrEmpty(Convert.ToString(bridge["error"])))
                    reason="（"+Convert.ToString(bridge["error"])+"）";
                Append(title+" · 受保护或非标准包，不提取。"+reason+"拖入游戏 EXE 可整包无损裁剪。");return;
            }
            if("bluebox".Equals(status)) title+=" · 尝试 BlueBox 静态解密";
            bool encrypted=info.ContainsKey("directory_encrypted") && Convert.ToBoolean(info["directory_encrypted"]);
            if(info.ContainsKey("file_encrypted")) {
                try { encrypted=encrypted || Convert.ToInt32(info["file_encrypted"])>0; } catch(FormatException) {}
            }
            bool embedded=info.ContainsKey("embedded") && Convert.ToBoolean(info["embedded"]);
            bool videosOnly=false;
            if(godot) {
                title+=" · PCK v"+info["version"]+" · 视频 "+info["videos"]+" 段";
                Append(title+" · 视频占 "+(Convert.ToInt64(info["video_bytes"])/1048576.0).ToString("N1")+" MiB");
                if(encrypted || embedded) {
                    string why=embedded ? (encrypted ? "嵌入且加密" : "嵌入 EXE") : "加密";
                    Append("Godot · "+why+" PCK，仅支持解包和密钥提取，不提供压缩/回封。");
                } else {
                    var profile=storage;
                    bool hasVideo=Convert.ToInt32(info["videos"])>0;
                    bool native=profile.godotAudioEnabled && profile.godotExtraMP3 && Convert.ToInt32(info["version"])==3 && Convert.ToString(info["godot"]).StartsWith("4.6.");
                    bool audio=native || profile.godotAudioEnabled && Convert.ToString(info["godot"]).StartsWith("4.7.") && Convert.ToInt32(info["version"])==4;
                    bool video=hasVideo && profile.godotVideo!="keep";
                    if(video && Convert.ToInt32(info["version"])==3 && profile.godotVideo=="av1"){
                        video=false;Append("PCK v3 不使用 AV1 播放扩展，视频保留原样。");
                    }
                    if(profile.godotAudioEnabled && !audio)Append("当前音频保持原样。4.6 独立 PCK v3 需另开 MP3 压缩，4.7 PCK v4 支持配音。");
                    if(audio || video) {
                        var mode=video?(profile.godotVideo=="av1"?"AV1 视频":"Theora 视频"):"";
                        if(audio)mode+=(video?" + ":"")+(native?"原生 MP3 重编码":"Opus 配音");
                        string target=native?"新 PCK":audio || profile.godotVideo=="av1"?"新游戏目录":"新 PCK";
                        var task=MessageBox.Show(this,"按当前设置进行有损压缩？\r\n"+mode+"  ·  "+target+"\r\n选择“否”进入解包选项。",
                            "Godot · 选择操作",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2);
                        if(task==DialogResult.Cancel)return;
                        if(task==DialogResult.Yes){await ExportGodotMedia(full,profile,audio,video,native);return;}
                    }
                }
                if(Convert.ToInt32(info["videos"])>0) {
                    var choice=MessageBox.Show(this,title+"\r\n仅提取视频？选择“否”解出全部原始资源。不会转码或修改原包。",
                        "Godot 解包",MessageBoxButtons.YesNoCancel,MessageBoxIcon.Question);
                    if(choice==DialogResult.Cancel)return;
                    videosOnly=choice==DialogResult.Yes;
                }
            }
            using(var picker=new FolderBrowserDialog {Description=title+"，选择解包到哪个目录下（自动新建子目录）"}) {
                if(picker.ShowDialog(this)!=DialogResult.OK)return;
                string parent=Path.GetFullPath(picker.SelectedPath);
                if(Linked(parent) || ContainsPath(Base.TrimEnd(Path.DirectorySeparatorChar),parent) || ContainsPath(GameFolder,parent) || ContainsPath(RuntimeFolder,parent) || ContainsPath(Path.GetDirectoryName(full),parent))
                    throw new IOException("请选择游戏、工具和库目录之外的普通目录。");
                string dest=Path.Combine(parent,Path.GetFileName(full)+(videosOnly?"-videos":"-unpacked"));
                Append("解包并校验："+title);
                if(godot) {
                    int shown=0;
                    object extractConfig=isExe ? (object)new {action=videosOnly?"stage-videos":"extract",path=full,exe=full,dest,progress=true}
                                               : (object)new {action=videosOnly?"stage-videos":"extract",path=full,dest,progress=true};
                    await RunWorker(script,extractConfig,line=>{
                        if(!line.StartsWith("{"))return;
                        var tick=Json.Deserialize<Dictionary<string,object>>(line);
                        if(!tick.ContainsKey("event"))return;
                        var percent=(int)(100.0*Convert.ToInt64(tick["completed_bytes"])/Math.Max(1L,Convert.ToInt64(tick["total_bytes"])));
                        if(percent>=shown+5 || tick["completed"].Equals(tick["total"])) {
                            Append("Godot · "+percent+"% · "+tick["completed"]+" / "+tick["total"]);
                            shown=percent;
                        }
                    });
                } else {
                    string extractResult=null;
                    await RunWorker(script,new {action="extract",path=full,dest},line=>extractResult=line);
                    if(!String.IsNullOrEmpty(extractResult)) {
                        try {
                            var done=Json.Deserialize<Dictionary<string,object>>(extractResult);
                            var warnings=done.ContainsKey("warnings") ? done["warnings"] as System.Collections.IEnumerable : null;
                            if(warnings!=null) foreach(var item in warnings) Append("BlueBox："+Convert.ToString(item));
                        } catch(Exception) {}
                    }
                }
                Append("解包完成："+dest);
            }
        } finally {busy=false;ShowSelection();}
    }
    async void EnqueuePaths(IEnumerable<string> paths) {
        if(paths==null)return;
        foreach (var path in paths) {
            try {
                var full=Path.GetFullPath(path);
                if(ContainsPath(full,GameFolder))throw new IOException("请选择具体的游戏文件夹。");
                bool godot=Paths.Equals(Path.GetExtension(full),".pck");
                bool embeddedGodot=File.Exists(full) && Paths.Equals(Path.GetExtension(full),".exe") && !File.Exists(Path.ChangeExtension(full,".pck")) && Game.IsGodot(full);
                if(File.Exists(full) && (godot || embeddedGodot || Paths.Equals(Path.GetExtension(full),".xp3"))) {
                    await ExtractArchive(full,godot || embeddedGodot);continue;
                }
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
    Game AddEntry(string exe,string name) {
        if (!exe.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || !File.Exists(exe) || Linked(exe))
            throw new IOException("找不到游戏主程序：" + exe + "。可以拖入游戏的 EXE 指定入口。");
        var game = Game.Read(exe, name);
        for(var parent=new DirectoryInfo(game.Root);parent!=null;parent=parent.Parent)
            if(Linked(parent.FullName) || parent.Name.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase))throw new IOException("请拖入实际游戏目录，不能使用链接或临时目录。");
        if (ContainsPath(GameFolder, game.Root) && !PlanFor(game).Engine && game.kind!="UnityFS") { RefreshLibrary(); return null; }
        var known=queue.FirstOrDefault(g=>Paths.Equals(g.exe,game.exe));
        if(known!=null)return known;
        queue.Add(game); jobs.Items.Add(game); jobs.SelectedItem = game; ShowSelection();
        return game;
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
            SyncAgent();
        }
        if(before.profiles.active!=storage.profiles.active || !storage.profiles.Current.Matches(before))SyncProfileControls();
        ApplyTheme(true);
        if (!Paths.Equals(before.Games,GameFolder) || !Paths.Equals(before.Runtimes,RuntimeFolder)) {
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
            if (g.kind=="Kiri LZ4") {
                await RunPython("rpg/kirikiri.py",new {action="launch",root=g.Root,exe=Path.GetFileName(g.exe)});
                return;
            }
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
            using (var p = g.Launch(key,storage.deltaWorkers,storage.deltaDirect,storage.webpCompensation,storage.deltaReuse)) {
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
                if(g.SharedGodot){
                    await Task.Run(()=>p.WaitForExit());
                    if(!IsDisposed && p.ExitCode!=0)Append("Godot 退出码 "+p.ExitCode+"，请检查公共组件版本、同名文件和游戏目录写权限。");
                }
                if (g.kind == "RVF" || g.kind=="Unity Delta") {
                    await Task.Run(() => p.WaitForExit());
                    if (!IsDisposed && p.ExitCode != 0) Append(g.kind=="RVF"?"RVF 启动器异常退出。":"Unity 差分运行失败，请检查 WinFsp x64 和资源目录。");
                }
            }
        } catch (Exception ex) { if (!IsDisposed) Error(ex.Message); }
        finally { launching--; if (!IsDisposed) ShowSelection(); }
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
        bool creatingRuntime=raw ? ImportDelta(g) : batch.Shared && (g.engine=="MV" || g.engine=="MZ");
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
        bool diff = unity && batch.UnityDiff && !raw;
        bool rgssPlain=false;
        string originalName = Path.GetFileName(g.Root);
        long before = !raw && !dry ? await Task.Run(()=>CompressionRatio.TryMeasure(g.Root,token),token) : 0;
        if (originalName.StartsWith(".dt-", StringComparison.OrdinalIgnoreCase)) throw new IOException("目录名使用了工具保留前缀 .dt-。");
        string suffix = raw ? "" : unity ? "-"+batch.UnityLabel : g.engine=="Godot" ? "-PCK" : g.engine=="Kirikiri" ? "-Kiri" : g.IsRgss ? "-RGSS" : batch.RpgDiffcut ? "-Delta" : "-Images";
        if(!raw && unity && g.UnityPacked)
            originalName=Game.WithoutPackSuffix(originalName);
        var output = Path.Combine(stage,"out");
        {
            token.ThrowIfCancellationRequested();
            if (raw) {
                await Task.Run(() => CopyTree(g.Root,output,token,new byte[1024*1024]),token);
                if (ImportDelta(g))
                    await RunPython("rpg/delta.py",new { action="import-delta", root=output, engine=g.engine, entry=Path.GetFileName(g.exe) },token,stage);
            }
            else if(g.engine=="Godot") {
                var sidecar=Path.ChangeExtension(g.exe,".pck");
                bool embedded=!File.Exists(sidecar);
                var source=embedded?g.exe:sidecar;
                var target=Path.Combine(output,Path.GetFileName(source));
                Append("Godot · "+batch.Media.Label(batch.GodotDiffcut,batch.GodotWebp,true)+" · "+batch.GodotWorkers+" 路");
                HashSet<string> exclude=null;
                if(batch.GodotSkipProject && !dry) {
                    var found=GodotSpace.Extras(g.Root);
                    if(found.Count>0 && MessageBox.Show(this,"不复制以下附带的工程目录？源目录不变。选择否将全部保留。\r\n"+
                        String.Join("\r\n",found),Text,MessageBoxButtons.YesNo,MessageBoxIcon.Question,MessageBoxDefaultButton.Button2)==DialogResult.Yes) {
                        exclude=found;
                        long excluded=await Task.Run(()=>found.Sum(p=>CompressionRatio.TryMeasure(p,token)),token);
                        if(before>0)before=Math.Max(0,before-excluded);
                        Append("Godot · 已排除附带工程 "+CompressionRatio.Format(excluded));
                    }
                }
                string receipt=null;
                if(batch.Lzx && !batch.GodotLossy && !batch.GodotWebp && !batch.GodotDiffcut && !batch.Media.Enabled) {
                    Append("Godot · 仅 LZX，原样复制 EXE 和 PCK");
                    await Task.Run(()=>CopyTree(g.Root,output,token,new byte[1024*1024],null,exclude),token);
                    if(!File.Exists(target))throw new IOException("Godot 主资源丢失");
                    receipt=Json.Serialize(new {format="godot-lzx-1",length=new FileInfo(target).Length});
                } else {
                    await Task.Run(()=>CopyTree(g.Root,output,token,new byte[1024*1024],source,exclude),token);

                    var cfg=new Dictionary<string,object> {
                        {"action","compact"},{"path",source},{"dest",target},{"workers",batch.GodotWorkers},
                        {"webp",batch.GodotWebp},{"deduplicate",batch.GodotDiffcut},{"webp_method",batch.GodotMethod},
                        {"webp_quality",batch.GodotQuality},{"progress",true},
                        {"mp3_opus",batch.GodotExtraMP3},{"texture_delta",batch.GodotDelta},{"lossy_ctex",batch.GodotLossy?batch.GodotLossyQuality:0}
                    };
                    batch.Media.Apply(cfg);
                    if(!embedded && batch.GodotExtraMP3 && batch.Media.Audio)Append("Godot · MP3：4.7 转 Opus；4.6 独立未加密 v3 以原生 MP3 128/80 kbps 重编码。");
                    if(embedded)Append("Godot · 嵌入 EXE 采用标准 footer 回封，独立包增强选项不适用。");
                    await RunWorker(GodotWorker(cfg),cfg,line=>{
                        var row=Json.Deserialize<Dictionary<string,object>>(line);
                        if(row.ContainsKey("event"))Append("Godot · "+row["phase"]+" "+row["completed"]+" / "+row["total"]);
                        else receipt=line;
                    },token,stage,message=>Append("Godot · "+message));
                    if(receipt==null || !File.Exists(target))throw new IOException("未生成已校验的 Godot 副本。");
                    var result=Json.Deserialize<Dictionary<string,object>>(receipt);
                    if(Convert.ToInt64(result["after"])!=new FileInfo(target).Length || Convert.ToInt32(result["verified"])!=Convert.ToInt32(result["files"]))
                        throw new IOException("Godot 产物复核失败。");
                    if(batch.GodotShareRuntime && result.ContainsKey("runtime_bytes") && Convert.ToInt64(result["runtime_bytes"])>0) {
                        var names=new[]{"dav1d.dll","deflate.dll","dctgodot.dll","THIRD-PARTY.txt"};
                        if(names.All(n=>!File.Exists(Path.Combine(g.Root,n))) && names.All(n=>File.Exists(Path.Combine(output,n)))) {
                            await RunPython("rpg/godot_shared.py",new {root=output},token,stage);
                            result["runtime_shared_bytes"]=result["runtime_bytes"];result["runtime_bytes"]=0;
                            receipt=Json.Serialize(result);
                        }
                    }
                    if(result.ContainsKey("lossy_ctex"))
                        Append("Godot · 有损贴图 "+result["lossy_ctex"]+"，差分 "+result["image_delta"]);
                    if(batch.Media.Enabled) {
                        Append("Godot · 采用视频 "+result["videos"]+" 段，保留音轨 "+result["soundtracks"]+" 条，Opus 配音 "+result["voices"]+" 段");
                    }
                    if(result.ContainsKey("notes"))
                        foreach(var reason in (System.Collections.IEnumerable)result["notes"])Append("Godot · "+reason);
                    Append("Godot · 合并 "+result["duplicates"]+" 项，重编码 "+result["webp"]+" 张，复核 "+result["verified"]+" 项，节省 "+CompressionRatio.Format(Convert.ToInt64(result["saved"])));
                    if(Convert.ToInt64(result["saved"])==0)Append("未发现可缩小的资源，副本保留原包。");
                }
                using(var stream=new FileStream(Path.Combine(output,".diffcut-godot.json"),FileMode.CreateNew,FileAccess.Write))
                using(var writer=new StreamWriter(stream,new UTF8Encoding(false)))writer.Write(receipt);
            }
            else if(g.engine=="Kirikiri") {
                Append("Kirikiri · "+(batch.KiriLevel>0?"LZ4 HC "+batch.KiriLevel:"LZ4")+" · "+batch.KiriWorkers+" 路 · 差分与去重"+(batch.KiriDelta?"开":"关")+" · 外置 PIMG "+(batch.KiriPimg?"压缩":"保留")+" · 音频压缩"+(batch.KiriAudio?"开":"关")+" · 视频压缩"+(batch.KiriVideo?"开":"关"));
                await RunPython("rpg/kirikiri.py",new {action="build",root=g.Root,dest=output,exe=Path.GetFileName(g.exe),workers=batch.KiriWorkers,level=batch.KiriLevel,delta=batch.KiriDelta,pimg=batch.KiriPimg,audio=batch.KiriAudio,video=batch.KiriVideo},token,stage);
            }
            else {
                object input = unity ? (object)new { action=batch.Repack?"unity-repack":diff?"unity-diff":null, library_layout=batch.Repack?g.kind=="Unity Delta":diff, unity_diff=diff, root=g.Root, exe=Path.GetFileName(g.exe), dest=output, lzma=option%2==1, crunch=!diff && option>1 && (batch.Repack || g.kind=="原版"), with_bundles=batch.WithBundles, preview=dry, quality=batch.Quality, threads=batch.Threads }
                    : new { root=g.Root, engine=g.engine, dest=output, diffcut=batch.RpgDiffcut, shared=batch.Shared, exe=Path.GetFileName(g.exe), level=batch.Level, workers=batch.Workers,
                            delta_mode=batch.DeltaMode, image_format=batch.ImageFormat, image_reencode=batch.ImageReencode, webp_compensation=batch.WebPCompensation, webp_method=batch.WebPMethod, webp_quality=batch.WebPQuality, audio=batch.Audio, video=batch.Video, video_preset=batch.Video==null?null:batch.VideoPreset, video_crf=batch.Video==null?(int?)null:batch.VideoCrf };
                if(unity && (batch.Audio>0 || batch.Video!=null))
                    Append("Unity · 内置影音保留原编码与索引。"+(batch.Lzx?"静态资源将应用无损 LZX。":"可在右侧磁盘压缩选择仅影音和资源包。"));
                try {
                    await RunPython(unity ? "unity.py" : "rpg/delta.py", input,token,stage);
                } catch(IOException ex) {
                    if(!g.IsRgss || !batch.Lzx || !ex.Message.Contains("计入索引后无净收益") || Directory.Exists(output))throw;
                    rgssPlain=true;
                }
                if(rgssPlain) {
                    Append("RGSS · 计入索引后无净收益，仅对原样副本应用 LZX。");
                    suffix="";
                    await Task.Run(()=>CopyTree(g.Root,output,token,new byte[1024*1024]),token);
                }
            }
            token.ThrowIfCancellationRequested();
            if (dry) return;
            var exe = Path.Combine(output, Path.GetFileName(g.exe));
            if (unity && !raw && File.Exists(exe)) {
                bool fallback=diff && Game.Read(exe).kind=="UnityFS";
                if(fallback)diff=false;
                // A preserved HIDC or smaller existing main archive can keep its original codec.
                if(!diff && g.UnityPacked) {
                    try {
                        var labels=await ReadUnityCodecs(new[]{exe},token);
                        if(labels!=null && labels.Length==1 && (labels[0]=="LZMA" || labels[0]=="LZ4HC" || labels[0]=="LZ4"))
                            suffix="-"+labels[0];
                    } catch(IOException ex) {Append("无法复核主容器编码："+ex.Message);}
                }
                if(fallback)Append("差分未缩小，保留普通 "+suffix.Substring(1)+" 包。");
                if(diff)suffix+="-Delta";
            }
            var marker = Path.Combine(output, Game.Marker);
            if ((raw ? ImportDelta(g) : !unity && g.engine!="Godot" && batch.Shared) && File.Exists(marker)) {
                if (!Paths.Equals(LibraryEntry(output), marker) || Game.Read(marker).engine != g.engine || File.Exists(exe))
                    throw new IOException("无法验证公共运行库入口。");
            } else {
                if (!File.Exists(exe) || (!raw && (unity ? Game.Read(exe).kind!=(diff?"Unity Delta":"UnityFS") : g.engine=="Godot" ? Game.Read(exe).kind!="PCK 裁剪" : g.engine=="Kirikiri" ? Game.Read(exe).kind!="Kiri LZ4" : rgssPlain ? Game.Read(exe).kind!="原版" : !Game.Read(exe).ProcessedRpg)))
                    throw new IOException("无法验证成品启动程序。");
                var manifest = Path.Combine(output, ".diffcut-entry");
                if (!Paths.Equals(LibraryEntry(output), exe) || !Paths.Equals(EntryPoint(output), exe))
                    File.WriteAllText(manifest, Path.GetFileName(exe), Encoding.UTF8);
            }
            long saved=0;
            if(batch.PlanFor(g).Lzx) {
                Append("正在对新副本的静态资源应用 LZX…");
                var result=await Task.Run(()=>DiskLayer.Apply(output,token,false),token);
                Append(result.Describe(false));
                saved=result.Saved;
            } else if(batch.PlanFor(g).Ntfs) {
                Append("正在对新副本应用 NTFS 压缩…");
                var result=await Task.Run(()=>NtfsCompression.Apply(output,token),token);
                Append(result.Describe());
                saved=result.Saved;
            }
            if(before>0 || saved>0) {
                long logical=await Task.Run(()=>CompressionRatio.TryMeasure(output,token),token);
                if(raw)before=logical;
                long after=await Task.Run(()=>DiskLayer.Measure(output,token).Actual,token);
                if(after>0) Append("体积  "+CompressionRatio.Describe(before,after));
                try {
                    // Only replace a prior NTFS receipt on the new, private engine output.
                    if(!raw && g.kind=="原版" && g.OriginalBytes>0) {
                        long original,packed;
                        CompressionRatio.Read(output,out original,out packed);
                        if(original==g.OriginalBytes && packed==g.PackedBytes)
                            File.Delete(Path.Combine(output,".diffcut-size.txt"));
                    }
                    CompressionRatio.Save(output,batch.Repack && g.OriginalBytes>0 ? g.OriginalBytes : before,after);
                }
                catch(IOException ex) { Append("未记录压缩率："+ex.Message); }
                catch(UnauthorizedAccessException ex) { Append("未记录压缩率："+ex.Message); }
            }
            if(!raw && g.engine=="Kirikiri" && originalName.Any(c=>c>127) && Directory.GetFiles(g.Root,"*.exe").Length>1) {
                var ascii=Directory.GetFiles(g.Root,"*.exe").Where(path=>!Linked(path) && File.Exists(path+".sig"))
                    .Select(Path.GetFileNameWithoutExtension).Where(stem=>stem.All(c=>c<128)).ToArray();
                if(ascii.Length==1)originalName=ascii[0];
            }
            var final = FreeDestination(originalName + suffix);
            token.ThrowIfCancellationRequested();
            Directory.Move(output, final);
            Append("已加入游戏库  " + Path.GetFileName(final));
        }
    }
    async Task RunPython(string script, object input, System.Threading.CancellationToken token=default(System.Threading.CancellationToken),string stage=null) {
        await RunWorker(script,input,Append,token,stage,Append);
    }
    static async Task RunWorker(string script, object input, Action<string> log, System.Threading.CancellationToken token=default(System.Threading.CancellationToken),string stage=null,Action<string> warning=null) {
        var start=new ProcessStartInfo(Python, "-B -X utf8 -u " + script) { WorkingDirectory=Base, UseShellExecute=false, CreateNoWindow=true,
            RedirectStandardOutput=true, RedirectStandardError=true, RedirectStandardInput=true, StandardOutputEncoding=Encoding.UTF8, StandardErrorEncoding=Encoding.UTF8 };
        start.EnvironmentVariables.Remove("PYTHONHOME"); start.EnvironmentVariables.Remove("PYTHONPATH");
        start.EnvironmentVariables["DIFFCUT_RUNTIME"]=RuntimeFolder;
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
            if (p.ExitCode != 0) throw new IOException(message.Length>0?message.Trim():"处理失败。返回码 " + p.ExitCode);
            if (message.Length > 0 && warning!=null) warning(message.TrimEnd());
        }
    }
    public async Task ProcessQueue(bool raw, bool all, bool dry = false) {
        if (busy || (dry && unityDiff.Checked)) return;
        var chosen = jobs.SelectedItem as Game;
        var pending = all ? queue.ToArray() : chosen == null ? new Game[0] : new[] { chosen };
        await ProcessPending(pending,raw,dry);
    }
    async Task ProcessPending(Game[] pending,bool raw,bool dry,Action<Game,string> report=null) {
        if(busy || pending.Length==0)return;
        running=new System.Threading.CancellationTokenSource();
        var batch=activeBatch=new Batch(this,running.Token,raw);
        busy = true; jobs.Invalidate(); ShowSelection();
        try {
            int ordinal=0;
            foreach (var game in pending) {
                ordinal++;
                if(batch.Token.IsCancellationRequested)break;
                if(report!=null)report(game,"running");
                Append("开始  " + game.Title);
                try {
                    if (Linked(GameFolder) || !File.Exists(game.exe) || Linked(game.exe) || Linked(game.Root)) throw new IOException("找不到可用的游戏目录或文件。");
                    if (ContainsPath(game.Root, GameFolder) || ContainsPath(game.Root, RuntimeFolder) || ContainsPath(RuntimeFolder, game.Root))
                        throw new IOException("输入游戏不能包含库目录，也不能位于运行库内。请检查存储位置。");
                    var now = Game.Read(game.exe);
                    if (!raw && !CanProcess(now)) {if(report!=null)report(game,"unavailable");continue;}
                    var supported=batch.PlanFor(now).Engine;
                    if (dry && !(supported && now.engine == "Unity")) {if(report!=null)report(game,"unavailable");continue;}
                    if (!raw && supported && now.engine=="Unity") {
                        Append("Unity  "+batch.UnityLabel+(batch.UnityDiff?"  ·  图片差分  ·  线程 "+batch.Threads+"  ·  跳过 HIDC":
                            dry?"  ·  预估体积":batch.Codec>1 && now.kind=="原版"?"  +  Crunch":"  ·  无损打包"));
                        if(now.kind=="UnityFS" && batch.Codec>1)
                            Append("已有主容器，保留原纹理编码，不再应用 Crunch。");
                    }
                    bool inLibrary=(raw || !supported) && ContainsPath(GameFolder,now.Root);
                    if(inLibrary)Append("游戏已在内部目录。");
                    else {
                        if(lanBubble!=null && !raw && !dry && supported)lanBubble.StartLocal(game.Title,ordinal,pending.Length);
                        try{await ProcessGame(now,raw || !supported,dry,batch);}
                        finally{if(lanBubble!=null)lanBubble.StopLocal();}
                    }
                    if (!dry) {
                        queue.Remove(game); jobs.Items.Remove(game);
                        try {RefreshLibrary();}catch(Exception ex) {Append("刷新游戏库失败："+ex.Message);}
                    }
                    if(report!=null)report(game,inLibrary?"already_in_library":dry?"previewed":"completed");
                } catch (Exception ex) {
                    if(batch.Token.IsCancellationRequested) {if(report!=null)report(game,"interrupted");break;}
                    if(report!=null)report(game,"failed");
                    Append(game.name + "：" + ex.Message);
                }
            }
        } finally {
            if(batch.Token.IsCancellationRequested)Append("已中断。已完成的游戏保留，未完成任务仍在队列中。");
            running.Dispose();running=null;
            activeBatch=null;jobs.Invalidate();
            busy = false;
            if (jobs.Items.Count > 0 && jobs.SelectedIndex < 0) jobs.SelectedIndex = 0;
            ShowSelection();
        }
    }
    void RunQueue(bool raw, bool all, bool dry = false) { StartQueue(raw, all, dry); }
    internal const string DistributionWarning="严禁将裁剪后的RPG Maker游戏直接分发，必须使用导出游戏。\r\n请勿将有损压缩后的游戏进行分发。";
    async void StartQueue(bool raw, bool all, bool dry) {
        var targets=all ? queue : new List<Game> { jobs.SelectedItem as Game };
        if (!raw && !dry && !unityDiff.Checked && codec.SelectedIndex > 1 && targets.Any(g=>g!=null && g.kind=="原版" && g.engine=="Unity")
            && MessageBox.Show(this, "Crunch 会有损重编码 Unity 纹理。继续？", Text, MessageBoxButtons.OKCancel) != DialogResult.OK) return;
        if (!raw && !dry && targets.Any(g=>g!=null && PlanFor(g).Engine && (g.engine=="MV" || g.engine=="MZ"))) {
            var warning=RpgCompressionWarning();
            if (MessageBox.Show(this,DistributionWarning+"\r\n\r\n"+warning+"原游戏不变。继续处理？",
                Text,MessageBoxButtons.OKCancel,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.OK) return;
        }
        await ProcessQueue(raw, all, dry);
    }
    string RpgCompressionWarning() {
        var warning=(storage.imageFormat=="webp-lossy" || storage.imageFormat=="png-lossy" ? "图片：有损 "+(storage.imageFormat=="png-lossy"?"PNG":"WebP")+"（质量 "+storage.webpQuality+"）。\r\n" : "")
            +(storage.audioEnabled ? "音频："+storage.AudioLabel+(storage.audioCodec=="opus" ? "，循环音频保留。\r\n" : storage.audioQuality<=3 ? "，将尝试重编码中等码率音乐，可能听出音质下降。\r\n" : "，按源码率筛选。\r\n") : "");
        if(storage.videoEnabled)warning+="视频："+storage.VideoLabel+"，音轨原样复制。\r\n";
        if(warning.Length>0)warning+="有损处理不可逆，完全还原也无法恢复原始画质或音质。\r\n";
        return warning;
    }
    // Use the portable profile only for an explicit request. Old CLI calls keep their defaults.
    internal static string GodotWorker(Dictionary<string,object> cfg) {
        object path;
        if(cfg.TryGetValue("path",out path) && Paths.Equals(Path.GetExtension(path as string),".exe")){
            cfg.Remove("mp3_opus");cfg.Remove("texture_delta");cfg.Remove("lossy_ctex");
            return "rpg/godot_pck.py";
        }
        return "rpg/godot_lab.py";
    }
    internal static void ApplyGodotSettings(Dictionary<string,object> cfg,StoragePaths profile=null) {
        var action=(string)cfg["action"];
        object use;
        bool selected=cfg.TryGetValue("use_settings",out use);
        if(selected) {
            if(!(use is bool) || (action!="compress-webp" && action!="compact"))throw new ArgumentException("use_settings 仅用于 compress-webp 或 compact");
            cfg.Remove("use_settings");
        }
        bool both=action=="compress-configured-media";
        if(!both && action!="compress-configured-video" && action!="compress-configured-audio" && (!selected || !(bool)use))return;
        var settings=profile??StoragePaths.Load();
        if(!cfg.ContainsKey("workers"))cfg["workers"]=settings.godotWorkers;
        if(action=="compact") {
            new GodotMedia(settings).Apply(cfg);
            if(!cfg.ContainsKey("deduplicate"))cfg["deduplicate"]=settings.godotDiffcut;
            if(!cfg.ContainsKey("lossy_ctex"))cfg["lossy_ctex"]=settings.godotLossy?settings.godotLossyQuality:0;
            if(!cfg.ContainsKey("texture_delta"))cfg["texture_delta"]=settings.godotDelta;
            if(!cfg.ContainsKey("mp3_opus"))cfg["mp3_opus"]=settings.godotExtraMP3;
            if(!cfg.ContainsKey("webp"))cfg["webp"]=settings.godotWebpEnabled;
            if(!cfg.ContainsKey("webp_method"))cfg["webp_method"]=settings.godotWebpMethod;
            if(!cfg.ContainsKey("webp_quality"))cfg["webp_quality"]=settings.godotWebpQuality;
            return;
        }
        if(both || action=="compress-configured-audio") {
            if(!settings.godotAudioEnabled)throw new ArgumentException("Godot 音频压缩已关闭。");
            cfg["action"]="compress-voice";
            if(!cfg.ContainsKey("opus_rate"))cfg["opus_rate"]=settings.godotCustomRate?settings.godotOpusRate:32;
            if(!both)return;
        }
        if(action=="compress-webp") {
            if(!settings.godotWebpEnabled)throw new ArgumentException("Godot WebP 压缩已关闭。");
            if(!cfg.ContainsKey("webp_method"))cfg["webp_method"]=settings.godotWebpMethod;
            if(!cfg.ContainsKey("webp_quality"))cfg["webp_quality"]=settings.godotWebpQuality;
            return;
        }
        if(settings.godotVideo=="keep")throw new ArgumentException("Godot 设置为保留原视频，请先启用视频压缩。");
        if(both)cfg["video_mode"]=settings.godotVideo;
        if(settings.godotVideo=="av1") {
            cfg["action"]=both?"compress-media":"compress-av1";
            if(!cfg.ContainsKey("av1_preset"))cfg["av1_preset"]=settings.godotCustomPreset?settings.godotAv1Preset:8;
            if(!cfg.ContainsKey("av1_crf"))cfg["av1_crf"]=settings.godotCustomCrf?settings.godotAv1Crf:35;
        } else {
            cfg["action"]=both?"compress-media":"compress-videos";
            if(!cfg.ContainsKey("theora_mode"))cfg["theora_mode"]=settings.godotVideo;
            if(!cfg.ContainsKey("quality"))cfg["quality"]=settings.godotCustomQuality?settings.godotTheoraQuality:6;
        }
    }
    internal static int NormalizeProcessEnvironment() {
        var variables=Environment.GetEnvironmentVariables();
        var groups=new Dictionary<string,List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach(System.Collections.DictionaryEntry item in variables) {
            string name=(string)item.Key;
            if(!groups.ContainsKey(name))groups[name]=new List<string>();
            groups[name].Add(name);
        }
        int repaired=0;
        foreach(var group in groups.Values) {
            if(group.Count<2)continue;
            group.Sort(StringComparer.Ordinal);
            string preferred=group.Find(name=>name==name.ToUpperInvariant())??group[0];
            string value=(string)variables[preferred];
            foreach(string name in group)Environment.SetEnvironmentVariable(name,null,EnvironmentVariableTarget.Process);
            Environment.SetEnvironmentVariable(preferred,value,EnvironmentVariableTarget.Process);
            repaired++;
        }
        return repaired;
    }
    [STAThread] static int Main(string[] args) {
        NormalizeProcessEnvironment();
        AppContext.SetSwitch("Switch.System.IO.UseLegacyPathHandling",false);
        AppContext.SetSwitch("Switch.System.IO.BlockLongPaths",false);
        if(args.Length==0 || (args.Length==1 && (args[0]=="--desktop" || args[0]=="--lan-login"))){
            bool login=args.Length>0 && args[0]=="--lan-login";
            try{return LanHost.StartDesktop(login);}catch(Exception ex){if(!login)MessageBox.Show(ex.Message,"DCTool · 启动失败");return 1;}
        }
        if(args.Length==2 && args[0]=="--lan-cut") return LanHost.Cut(args[1]);
        if(args.Length==1 && args[0]=="--bluebox") {
            Application.EnableVisualStyles();
            using(var window=new Library(false)) {
                window.Shown+=(sender,e)=>window.BeginInvoke(new Action(window.BrowseImages));
                Application.Run(window);
            }
            return 0;
        }
        if(args.Length==1 && args[0]=="--bluebox-index") {
            using(var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8)) {
                try { return new BlueBoxIndex().Run(input.ReadLine(),input.ReadLine())>0?0:1; }
                catch(Exception ex) { Console.Error.WriteLine(ex.Message); return 2; }
            }
        }
        if(args.Length==1 && args[0]=="--bluebox-backend") {
            using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
                string reply=null;
                try {
                    var request=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8).ReadLine();
                    var cfg=Json.Deserialize<Dictionary<string,object>>(request);
                    RunWorker("rpg/bluebox_backend.py",cfg,line=>reply=line).GetAwaiter().GetResult();
                    if(String.IsNullOrEmpty(reply))throw new IOException("蓝匣后端没有返回结果");
                    output.WriteLine(reply); return 0;
                } catch(Exception ex) {
                    output.WriteLine(reply!=null && reply.StartsWith("{",StringComparison.Ordinal) ? reply : Json.Serialize(new {protocol=1,ok=false,error=ex.Message}));
                    return 1;
                }
            }
        }
        if(args.Length==1 && (args[0]=="--kiri" || args[0]=="--godot")) {
            bool godot=args[0]=="--godot";
            // Automation entry point: UTF-8 JSON via stdin, no Unicode paths in command lines.
            using(var output=new StreamWriter(Console.OpenStandardOutput(),new UTF8Encoding(false))) {
                output.AutoFlush=true;
                try {
                    var input=new StreamReader(Console.OpenStandardInput(),Encoding.UTF8).ReadLine();
                    var cfg=Json.Deserialize<Dictionary<string,object>>(input);
                    var action=cfg["action"] as string;
                    if(action=="detect") {
                        var game=ResolveDirectGame((string)cfg["root"],(string)cfg["exe"]);
                        output.WriteLine(Json.Serialize(new {game.engine,game.kind}));return 0;
                    }
                    var allowed=godot ? new[]{"probe","list","videos","verify","extract","stage-videos","compact","findkey","compress-videos","compress-av1","compress-webp","compress-configured-video","compress-configured-audio","compress-configured-media","repack-encrypted"}
                                      : new[]{"build","list","extract","export","probe"};
                    if(!allowed.Contains(action))throw new ArgumentException("未知操作");
                    if(godot)ApplyGodotSettings(cfg);
                    else if(action=="build" && cfg.ContainsKey("use_settings")) {
                        if(!(cfg["use_settings"] is bool))throw new ArgumentException("use_settings 须为布尔值");
                        if((bool)cfg["use_settings"]) {
                            var k=StoragePaths.Load();
                            if(!cfg.ContainsKey("workers"))cfg["workers"]=k.kiriWorkers;
                            if(!cfg.ContainsKey("level"))cfg["level"]=k.kiriHigh?k.kiriLevel:0;
                            if(!cfg.ContainsKey("delta"))cfg["delta"]=k.kiriDelta;
                            if(!cfg.ContainsKey("pimg"))cfg["pimg"]=k.kiriPimg;
                            if(!cfg.ContainsKey("audio"))cfg["audio"]=k.kiriAudioEnabled;
                            if(!cfg.ContainsKey("video"))cfg["video"]=k.kiriVideoEnabled;
                        }
                        cfg.Remove("use_settings");
                    }
                    RunWorker(godot?GodotWorker(cfg):"rpg/kirikiri.py",cfg,output.WriteLine).GetAwaiter().GetResult();return 0;
                } catch(Exception ex){output.WriteLine(Json.Serialize(new {ok=false,error=ex.Message}));return 1;}
            }
        }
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
