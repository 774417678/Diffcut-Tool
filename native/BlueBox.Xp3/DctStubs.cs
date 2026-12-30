namespace BlueBox.Core;

// Minimal support types for the XP3-only DCTool build.
internal sealed record ResourceSlice(string Source, string Name, long Offset, long Length,
    byte[]? Decoded = null, string Decoder = "")
{
    public string? ArchiveLayout { get; init; }
    public string? ArchiveMember { get; init; }
}

public sealed class PgdRaster
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int OffsetX { get; init; }
    public int OffsetY { get; init; }
    public string Variant { get; init; } = "";
    public string BaseName { get; init; } = "";
    public byte[] Bgra { get; init; } = [];
}

public static class PgdDecoder
{
    public const int MaxPixels = 32_000_000;
}

internal static class PackageCoverage
{
    internal const int NameSampleLimit = 20;
    public static bool IsBootstrap(string name) => name.Equals("startup.tjs", StringComparison.OrdinalIgnoreCase);
}

public sealed record Xp3ProtectionCoverage(int ProtectedEntries, IReadOnlyDictionary<string, int> DirectoryByExtension,
    string Status, string? VerifiedProfile, int VoteSamples, int MatchingSamples, int RunnerUpSamples,
    IReadOnlyDictionary<string, int>? UnverifiedByExtension, string[] ConfigurationDiagnostics)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string[]? UnverifiedSample { get; init; }
}

public sealed record CoHxMemberIdentity(string EditionId, string Archive, string ArchiveSha256, int OuterIndex,
    string StoredName, int ArchiveSlot, int FilterFlag, string DomainHash, string FileHash, string ExpectedAdler32);

public static partial class Xp3Archive
{
    private sealed class HxOuter
    {
        public bool AllowPlain, Plain;
        public int Flags;
        public ModernIndexBlock Block;
        public List<Entry> Entries = [];
    }

    private static bool SegmentChecksumsOnly(List<Entry> entries) => entries.Count >= 2 &&
        entries.All(e => !e.Protected && e.Hash == 0 && e.Plain > 0 && e.Segments.Length > 0 &&
            e.Segments.All(s => s.Packed && s.Plain > 0 && s.Stored >= 6));

    internal sealed class MediaAudit
    {
        internal void Observe(string path, int number, string name, long stored, long plain, uint declared,
            string error, Func<byte[]> raw, CancellationToken token) { }
    }
}

internal static class KirikiriMedia
{
    internal static bool HasOpusHeader(ReadOnlySpan<byte> header)
    {
        if(header.Length<28 || !header.StartsWith("OggS\0"u8) || (header[5]&3)!=2 || header[26]==0)return false;
        int body=27+header[26];
        return body+19<=header.Length && header[27]>=19 && header[body..].StartsWith("OpusHead"u8) &&
            header[body+8] is >=1 and <=15 && header[body+9]>0;
    }
}

internal static class TlgImage
{
    internal static bool HasSignature(ReadOnlySpan<byte> data) => data.StartsWith("TLG0.0\0sds\x1a"u8) ||
        data.StartsWith("TLG5.0\0raw\x1a"u8) || data.StartsWith("TLG6.0\0raw\x1a"u8);
}


internal static class SafeFiles
{
    internal static string Child(string root, string relative)
    {
        if (string.IsNullOrWhiteSpace(relative) || Path.IsPathRooted(relative) || relative.Contains(':'))
            throw new InvalidDataException("资源名称不是安全的相对路径。");
        var parts = relative.Replace('\\', '/').Split('/');
        foreach (var part in parts)
        {
            if (part is "" or "." or ".." || part.EndsWith(' ') || part.EndsWith('.') ||
                part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
                throw new InvalidDataException("资源名称包含非法路径。");
            int dot = part.IndexOf('.');
            var stem = (dot < 0 ? part : part[..dot]).ToUpperInvariant();
            if (stem is "CON" or "PRN" or "AUX" or "NUL" ||
                (stem.Length == 4 && (stem.StartsWith("COM", StringComparison.Ordinal) || stem.StartsWith("LPT", StringComparison.Ordinal)) &&
                 char.IsAsciiDigit(stem[3])))
                throw new InvalidDataException("资源名称使用保留设备名。");
            if (part.Equals(".git", StringComparison.OrdinalIgnoreCase)) throw new InvalidDataException("资源名称包含受保护目录。");
        }
        return Path.Combine(root, Path.Combine(parts));
    }

    internal static void CheckProjectPath(string root, string path)
    {
        string full = Path.GetFullPath(path);
        string baseFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路径越过项目目录。");
    }

    internal static string TruncateFileName(string name, int max) =>
        max <= 0 ? "" : name.Length <= max ? name : name[..max];

    internal static string HashStream(Stream input, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(input));
    }
}

internal static class DataJson
{
    static DataJson()
    {
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    public static readonly System.Text.Json.JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        WriteIndented = true
    };

    public static System.Text.Encoding Japanese => System.Text.Encoding.GetEncoding(932);

    public static void Save<T>(string path, T value)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, System.Text.Json.JsonSerializer.Serialize(value, Options));
    }
}

internal static class BlindRoundPaths
{
    internal static string Current => AppContext.BaseDirectory;
    internal static string DefaultState => AppContext.BaseDirectory;
}

internal static class AgentPaths
{
    internal static string Input(string path, bool allowMissing = false)
    {
        if (!allowMissing && !File.Exists(path) && !Directory.Exists(path))
            throw new FileNotFoundException("输入不存在。", path);
        return Path.GetFullPath(path);
    }
}

internal static class ProjectOrganizer
{
    internal static void CheckPath(string root, string path)
    {
        string full = Path.GetFullPath(path);
        string baseFull = Path.GetFullPath(root).TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!full.StartsWith(baseFull, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("路径越过项目目录。");
    }
}

internal static class KagScript
{
    internal static string Decode(byte[] data, out string encoding)
    {
        if (data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF)
        { encoding = "utf-8"; return new System.Text.UTF8Encoding(false, true).GetString(data, 3, data.Length - 3); }
        if (data.Length >= 2 && data[0] == 0xFF && data[1] == 0xFE)
        { encoding = "utf-16le"; return new System.Text.UnicodeEncoding(false, true, true).GetString(data, 2, data.Length - 2); }
        if (data.Length >= 2 && data[0] == 0xFE && data[1] == 0xFF)
        { encoding = "utf-16be"; return new System.Text.UnicodeEncoding(true, true, true).GetString(data, 2, data.Length - 2); }
        try { encoding = "utf-8"; return new System.Text.UTF8Encoding(false, true).GetString(data); }
        catch (System.Text.DecoderFallbackException)
        { encoding = "shift_jis"; return DataJson.Japanese.GetString(data); }
    }
}

internal static class Xp3Hxv4Compat
{
    internal static string Magic(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length >= 8 && bytes[0] == 0x89 && bytes[1..].StartsWith("PNG\r\n\x1a\n"u8)) return "PNG";
        if (bytes.StartsWith("RIFF"u8) && bytes.Length >= 12 && bytes[8..].StartsWith("WEBP"u8)) return "WebP";
        if (bytes.StartsWith("TLG0.0"u8) || bytes.StartsWith("TLG5.0"u8) || bytes.StartsWith("TLG6.0"u8)) return "TLG";
        if (bytes.StartsWith("PSB\0"u8)) return "PSB";
        if (bytes.StartsWith("PIMG"u8)) return "PIMG";
        if (bytes.StartsWith("OggS"u8)) return "OGG";
        if (bytes.StartsWith("TJS2"u8)) return "TJS";
        if (bytes.StartsWith("MDF\0"u8) || bytes.StartsWith("mdf\0"u8)) return "MDF";
        if (bytes.Length >= 3 && bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255) return "JPEG";
        return "unknown";
    }
}
