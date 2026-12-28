using System;
using System.IO;
using System.Web.Script.Serialization;

// Keep the paths file beside the launcher. Relative settings follow the portable folder.
public sealed class StoragePaths {
    internal const string DefaultGame = "game";
    internal const int DefaultWorkers = 12, DefaultUnityThreads = 14;
    internal const int DefaultDeltaWorkers = 2, MaxDeltaWorkers = 4;
    public string runtime { get; set; }
    public string game { get; set; }
    // Stored with the portable path so a single atomic save commits the whole dialog.
    public string theme { get; set; }
    public bool agent { get; set; }
    public bool updates { get; set; }
    public bool doubleClick { get; set; }
    public bool share { get; set; }
    public int level { get; set; }
    public int workers { get; set; }
    public int deltaWorkers { get; set; }
    public bool rgssDelta { get; set; }
    public bool deltaDirect { get; set; }
    public int webp { get; set; }
    public int webpMethod { get; set; }
    public int webpQuality { get; set; }
    public bool audioEnabled { get; set; }
    public int audioQuality { get; set; }
    public string ntfs { get; set; }
    public int unity { get; set; }
    public bool unityDiff { get; set; }
    public bool withBundles { get; set; }
    public int quality { get; set; }
    public int threads { get; set; }
    public StoragePaths() {
        runtime = "runtime"; game = DefaultGame; theme = "dark"; ntfs = "auto";
        agent = updates = doubleClick = share = true;
        level = 9; workers = DefaultWorkers; deltaWorkers = DefaultDeltaWorkers; webp = 1; webpMethod = 6; webpQuality = 92;
        unity = 0; unityDiff = false; withBundles = true; quality = 255; threads = DefaultUnityThreads; audioEnabled = false; audioQuality = 7;
    }
    internal void Normalize() {
        if (theme != "light" && theme != "dark" && theme != "system") theme = "dark";
        if (level != 1 && level != 3 && level != 6 && level != 9) level = 9;
        if (workers < 1 || workers > 16) workers = DefaultWorkers;
        deltaWorkers = ValidDeltaWorkers(deltaWorkers);
        if (webp < 0 || webp > 2) webp = 1;
        if (webpMethod < 0 || webpMethod > 6) webpMethod = 6;
        if (webpQuality < 0 || webpQuality > 100) webpQuality = 92;
        if (ntfs != "on" && ntfs != "off") ntfs = "auto";
        if (unity < 0 || unity > 3) unity = 0;
        if (audioQuality < 1 || audioQuality > 9) audioQuality = 7;
        if (quality < 1 || quality > 255) quality = 255;
        if (threads < 1 || threads > 16) threads = DefaultUnityThreads;
    }
    internal static int ValidDeltaWorkers(int count) {
        return count >= 0 && count <= MaxDeltaWorkers ? count : DefaultDeltaWorkers;
    }
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string Settings { get { return Path.Combine(Library.Base, "diffcut-paths.json"); } }
    public string Games { get { return Resolve(game); } }
    public string Runtimes { get { return Resolve(runtime); } }
    static string Resolve(string value) {
        if (String.IsNullOrWhiteSpace(value)) throw new IOException("路径不能为空。");
        value = value.Trim();
        if (Path.IsPathRooted(value) && !(value.Length >= 3 && value[1] == ':' && (value[2] == '\\' || value[2] == '/')))
            throw new IOException("请选择本地完整路径或相对于启动器的路径。");
        var full = Path.GetFullPath(Path.Combine(Library.Base, value));
        if (full.Length <= Path.GetPathRoot(full).Length) throw new IOException("请为库选择独立文件夹，不要使用磁盘根目录。");
        return full.TrimEnd('\\');
    }
    static bool Contains(string root, string path) {
        return (path.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
    static string Portable(string full) {
        return Contains(Library.Base, full) ? full.Substring(Library.Base.Length) : full;
    }
    public void Validate() {
        string a = Games, b = Runtimes;
        if (Contains(a,b) || Contains(b,a)) throw new IOException("游戏库和运行库不能相同或互相嵌套。");
        foreach (var path in new[] { a, b }) {
            if (Contains(path, Library.Base) || Contains(Path.Combine(Library.Base, "engine"), path) || Contains(Path.Combine(Library.Base, "rpg"), path))
                throw new IOException("请选择独立的库目录，不要包含启动器或使用程序组件目录。");
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不支持链接目录：" + dir.FullName);
        }
        foreach (var path in new[] { a, b }) {
            Directory.CreateDirectory(path);
            using (new FileStream(Path.Combine(path, ".dt-write-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
    }
    public static StoragePaths Load() {
        if (!File.Exists(Settings)) return new StoragePaths();
        var paths = Json.Deserialize<StoragePaths>(File.ReadAllText(Settings));
        if (paths == null) throw new IOException("存储设置无效。");
        paths.Normalize();
        return paths;
    }
    public void Save() {
        Validate();
        string temp = Settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Normalize();
            File.WriteAllText(temp, Json.Serialize(new { game=Portable(Games), runtime=Portable(Runtimes), theme, agent, updates, doubleClick,
                level, workers, deltaWorkers, deltaDirect, rgssDelta, share, webp, webpMethod, webpQuality, audioEnabled, audioQuality, ntfs, unity, unityDiff, withBundles, quality, threads }));
            if (File.Exists(Settings)) File.Replace(temp, Settings, null);
            else File.Move(temp, Settings);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
