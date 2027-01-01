using System;
using System.IO;
using System.Web.Script.Serialization;

// Keep the paths file beside the launcher. Relative settings follow the portable folder.
public sealed class StoragePaths {
    internal const string DefaultGame = "game";
    internal const int DefaultWorkers = 12, DefaultUnityThreads = 14, DefaultKiriWorkers = 8, DefaultGodotWorkers = 12;
    internal const int DefaultDeltaWorkers = 2, MaxDeltaWorkers = 4;
    public CompressionProfiles profiles {get;set;}
    // Shared commit for a template applied to a draft and an edited settings dialog.
    internal void CommitCompression(CompressionProfiles book) {
        Normalize();
        profiles=book;
        book.Track(this);
        Save();
    }
    // The worker never receives a template id, a profile collection or a live control.
    internal StoragePaths WorkerSettings() {
        var s=(StoragePaths)MemberwiseClone();
        s.profiles=null;
        s.Normalize();
        return s;
    }
    internal StoragePaths Draft(){var s=(StoragePaths)MemberwiseClone();s.profiles=profiles==null?null:profiles.Copy();return s;}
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
    public bool rpgDiffcut { get; set; }
    public bool godotExtraMP3 { get; set; }
    public bool godotLossy { get; set; }
    public int godotLossyQuality { get; set; }
    public bool lzx { get; set; }
    public bool godotLzx { get{return false;} set{if(value)lzx=true;} } // migrate lab settings
    public bool godotShareRuntime { get; set; }
    public bool godotSkipProject { get; set; }
    public bool godotDelta { get; set; }
    public bool godotDiffcut { get; set; }
    public bool rgssDelta { get; set; }
    public bool deltaReuse { get; set; }
    public bool deltaDirect { get; set; }
    public int deltaMode { get; set; }
    public bool webpCompensation { get; set; }
    internal static readonly string[] Formats = { "png", "png-lossy", "webp", "webp-lossy", "auto" };
    public string imageFormat { get; set; }
    public bool imageReencode { get; set; }
    public int webp { get; set; }
    public int webpMethod { get; set; }
    public int webpQuality { get; set; }
    public bool videoEnabled { get; set; }
    public string videoCodec { get; set; }
    public bool audioEnabled { get; set; }
    public int audioQuality { get; set; }
    public string audioCodec { get; set; }
    public int opusRate { get; set; }
    internal static readonly int[] OpusRates = {128,160,192,256};
    internal static readonly string[] HevcPresets = {"ultrafast","superfast","veryfast","faster","fast","medium","slow","slower","veryslow","placebo"};
    public int av1Preset { get; set; }
    public int av1Crf { get; set; }
    public string hevcPreset { get; set; }
    public int hevcCrf { get; set; }
    public bool godotAudioEnabled { get; set; }
    public int godotOpusRate { get; set; }
    public bool godotCustomRate { get; set; }
    public bool godotCustomPreset { get; set; }
    public bool godotCustomCrf { get; set; }
    public bool godotCustomQuality { get; set; }
    public bool godotWebpEnabled { get; set; }
    public string godotLastVideo { get; set; }
    public int kiriWorkers { get; set; }
    public int kiriLevel { get; set; }
    public bool kiriDelta { get; set; }
    public bool kiriPimg { get; set; }
    public bool kiriAudioEnabled { get; set; }
    public bool kiriVideoEnabled { get; set; }
    public bool kiriHigh { get; set; }
    public string godotVideo { get; set; }
    public int godotWorkers { get; set; }
    public int godotTheoraQuality { get; set; }
    public int godotAv1Preset { get; set; }
    public int godotAv1Crf { get; set; }
    public int godotWebpMethod { get; set; }
    public int godotWebpQuality { get; set; }
    internal static readonly string[] GodotVideos = {"keep","inter","av1"};
    internal int AudioProfile { get {return audioCodec=="opus"?opusRate:audioQuality;} }
    internal string AudioLabel { get {return audioCodec=="opus"?"Opus "+opusRate+" / "+(opusRate/2)+" kbps（双 / 单）":"Vorbis Q"+audioQuality;} }
    internal string VideoPreset { get {return videoCodec=="hevc"?hevcPreset:av1Preset.ToString(System.Globalization.CultureInfo.InvariantCulture);} }
    internal int VideoCrf { get {return videoCodec=="hevc"?hevcCrf:av1Crf;} }
    internal string VideoLabel { get {return (videoCodec=="hevc"?"H.265":"AV1")+" · "+VideoPreset+" · CRF "+VideoCrf;} }
    public string ntfs { get; set; }
    public int unity { get; set; }
    public bool unityDiff { get; set; }
    public bool withBundles { get; set; }
    public int quality { get; set; }
    public int threads { get; set; }
    public StoragePaths() {
        runtime = "runtime"; game = DefaultGame; theme = "dark"; ntfs = "auto";
        agent = updates = doubleClick = share = true;
        level = 9; workers = DefaultWorkers; deltaWorkers = DefaultDeltaWorkers; deltaReuse = true; deltaDirect = true; imageFormat = "auto"; imageReencode = false; webp = 1; webpMethod = 6; webpQuality = 92;
        unity = 0; unityDiff = false; withBundles = true; quality = 255; threads = DefaultUnityThreads; videoCodec = "av1"; audioEnabled = false; audioQuality = 7; opusRate = 192;
        av1Preset=8; av1Crf=35; hevcPreset="medium"; hevcCrf=26;
        rpgDiffcut=godotDiffcut=true;
        kiriWorkers=DefaultKiriWorkers;kiriDelta=kiriPimg=true;kiriLevel=9;
        godotOpusRate=32;godotLastVideo="inter";
        godotCustomRate=godotCustomPreset=godotCustomCrf=godotCustomQuality=godotWebpEnabled=true;
        godotVideo="keep"; godotWorkers=DefaultGodotWorkers; godotTheoraQuality=6; godotAv1Preset=8; godotAv1Crf=35; godotWebpMethod=6; godotWebpQuality=92; godotLossyQuality=72;
    }
    internal void Normalize() {
        rgssDelta=rpgDiffcut; // legacy serialized alias, not an independent switch
        if (theme != "light" && theme != "dark" && theme != "system") theme = "dark";
        if (level != 1 && level != 3 && level != 6 && level != 9) level = 9;
        if (workers < 1 || workers > 16) workers = DefaultWorkers;
        if (deltaMode < 0 || deltaMode > 2) deltaMode = 0;
        deltaWorkers = ValidDeltaWorkers(deltaWorkers);
        if (Array.IndexOf(Formats,imageFormat)<0) imageFormat="auto";
        webp = imageFormat.StartsWith("png",StringComparison.Ordinal) ? 0 : imageFormat=="webp-lossy" ? 2 : 1;
        if (webpMethod < 0 || webpMethod > 6) webpMethod = 6;
        if (webpQuality < 0 || webpQuality > 100) webpQuality = 92;
        if (ntfs != "on" && ntfs != "off") ntfs = "auto";
        if (unity < 0 || unity > 3) unity = 0;
        if (videoCodec != "hevc") videoCodec = "av1";
        if(audioCodec==null && Array.IndexOf(OpusRates,audioQuality)>=0) {audioCodec="opus";opusRate=audioQuality;}
        if(audioCodec!="opus")audioCodec="vorbis";
        if (audioQuality < 1 || audioQuality > 9) audioQuality = 7;
        if(Array.IndexOf(OpusRates,opusRate)<0)opusRate=192;
        if(av1Preset<4 || av1Preset>12)av1Preset=8;
        if(av1Crf<0 || av1Crf>63)av1Crf=35;
        if(Array.IndexOf(HevcPresets,hevcPreset)<0)hevcPreset="medium";
        if(hevcCrf<0 || hevcCrf>51)hevcCrf=26;
        if(godotVideo=="intra")godotVideo="inter";
        if(Array.IndexOf(GodotVideos,godotVideo)<0)godotVideo="keep";
        if(godotVideo!="keep")godotLastVideo=godotVideo;
        if(Array.IndexOf(GodotVideos,godotLastVideo)<1)godotLastVideo="inter";
        if(godotOpusRate<24 || godotOpusRate>128)godotOpusRate=32;
        if(kiriWorkers<1 || kiriWorkers>8)kiriWorkers=DefaultKiriWorkers;
        if(kiriLevel<3 || kiriLevel>12)kiriLevel=9;
        if(godotWorkers<1 || godotWorkers>16)godotWorkers=DefaultGodotWorkers;
        if(godotTheoraQuality<0 || godotTheoraQuality>10)godotTheoraQuality=6;
        if(godotAv1Preset<4 || godotAv1Preset>12)godotAv1Preset=8;
        if(godotAv1Crf<0 || godotAv1Crf>63)godotAv1Crf=35;
        if(godotWebpMethod<0 || godotWebpMethod>6)godotWebpMethod=6;
        if(godotLossyQuality<1 || godotLossyQuality>100)godotLossyQuality=72;
        if(godotWebpQuality<0 || godotWebpQuality>100)godotWebpQuality=92;
        if (quality < 1 || quality > 255) quality = 255;
        if (threads < 1 || threads > 16) threads = DefaultUnityThreads;
    }
    internal static int ValidDeltaWorkers(int count) {
        return count >= 0 && count <= MaxDeltaWorkers ? count : DefaultDeltaWorkers;
    }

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
        if (!File.Exists(Settings)) { var defaults = new StoragePaths(); defaults.Normalize(); CompressionProfiles.Open(defaults); return defaults; }
        var paths = new JavaScriptSerializer().Deserialize<StoragePaths>(File.ReadAllText(Settings));
        if (paths == null) throw new IOException("存储设置无效。");
        paths.Normalize(); CompressionProfiles.Open(paths);
        return paths;
    }
    public void Save() {
        Validate();
        string temp = Settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            Normalize();
            File.WriteAllText(temp, new JavaScriptSerializer().Serialize(new { profiles, game=Portable(Games), runtime=Portable(Runtimes), theme, agent, updates, doubleClick,
                rpgDiffcut, godotDiffcut, godotExtraMP3, godotLossy, godotLossyQuality, lzx, godotShareRuntime, godotSkipProject, godotDelta, level, workers, deltaWorkers, deltaMode, deltaReuse, deltaDirect, webpCompensation, rgssDelta, share, imageFormat, imageReencode, webp, webpMethod, webpQuality, audioEnabled, audioCodec, audioQuality, opusRate, videoEnabled, videoCodec, av1Preset, av1Crf, hevcPreset, hevcCrf,
                kiriWorkers, kiriLevel, kiriDelta, kiriPimg, kiriHigh, kiriAudioEnabled, kiriVideoEnabled,
                godotAudioEnabled, godotOpusRate, godotCustomRate, godotCustomPreset, godotCustomCrf, godotCustomQuality, godotWebpEnabled, godotLastVideo,
                godotVideo, godotWorkers, godotTheoraQuality, godotAv1Preset, godotAv1Crf, godotWebpMethod, godotWebpQuality, ntfs, unity, unityDiff, withBundles, quality, threads }));
            if (File.Exists(Settings)) File.Replace(temp, Settings, null);
            else File.Move(temp, Settings);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}
