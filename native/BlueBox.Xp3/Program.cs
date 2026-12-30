using System.Security.Cryptography;
using System.Text.Json;

namespace BlueBox.Core;

// DCTool-only command surface: probe/inspect a single XP3 and extract verified payloads.
public static class Program
{
    private const int Version = 10205;
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Encoder = System.Text.Encodings.Web.JavaScriptEncoder.Default,
        WriteIndented = false
    };

    public static int Main(string[] args)
    {
        try
        {
            if (args.Length >= 1 && args[0] is "--version" or "version")
            {
                Emit("version", new { version = "1.2.5-dctool", coreVersion = Version });
                return 0;
            }
            if (args.Length < 2)
                return Fail("usage", "用法：dctool-bluebox probe <file> | extract <file> <dest> [origin]");
            string command = args[0].ToLowerInvariant();
            string path = Path.GetFullPath(args[1]);
            if (!File.Exists(path))
                return Fail(command, "输入文件不存在：" + path);
            long origin = command is "probe" or "inspect"
                ? (args.Length > 2 && long.TryParse(args[2], out long p1) ? p1 : 0)
                : (args.Length > 3 && long.TryParse(args[3], out long p2) ? p2 : 0);
            return command switch
            {
                "probe" or "inspect" => Probe(command, path, origin),
                "extract" => Extract(path, args.Length > 2 ? Path.GetFullPath(args[2]) : "", origin),
                _ => Fail(command, "未知命令：" + command)
            };
        }
        catch (Exception error)
        {
            return Fail(args.Length > 0 ? args[0] : "error", error.GetType().Name + "：" + error.Message);
        }
    }

    private static int Probe(string command, string path, long origin)
    {
        var report = Xp3Archive.Inspect(path, origin);
        var protection = report.Protection;
        var data = new
        {
            kind = "xp3",
            readable = report.DirectoryEntries > 0,
            directoryReadable = report.DirectoryEntries > 0,
            directoryEntries = report.DirectoryEntries,
            contentEntries = report.ContentEntries,
            rejectedEntries = report.RejectedEntries,
            placeholderEntries = report.PlaceholderEntries,
            protectedEntries = protection?.ProtectedEntries ?? 0,
            status = protection?.Status ?? "standard",
            verifiedProfile = protection?.VerifiedProfile,
            verified = report.Verified,
            sampled = report.Sampled,
            warning = report.Warning,
            protection
        };
        Emit(command, data);
        return 0;
    }

    private static int Extract(string path, string destination, long origin)
    {
        if (string.IsNullOrEmpty(destination))
            return Fail("extract", "缺少输出目录");
        if (File.Exists(destination))
            return Fail("extract", "输出路径不是目录：" + destination);
        if (Directory.Exists(destination) && Directory.EnumerateFileSystemEntries(destination).Any())
            return Fail("extract", "输出目录非空：" + destination);
        Directory.CreateDirectory(destination);
        var warnings = new List<string>();
        var rejected = new List<object>();
        var files = new List<object>();
        Xp3ProtectionCoverage? protection = null;
        long total = 0;
        using var source = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1024 * 1024, FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var slice in Xp3Archive.Read(path, origin, warnings, CancellationToken.None,
                     rejectedEntry: (sourcePath, name, reason) =>
                     {
                         if (rejected.Count < 200) rejected.Add(new { name, reason });
                     },
                     reportProtection: (_, value) => protection = value))
        {
            string name = slice.Name.Replace('\\', '/');
            string target;
            try { target = SafeFiles.Child(destination, name); }
            catch (InvalidDataException error)
            {
                if (warnings.Count < 200) warnings.Add(name + "：" + error.Message);
                continue;
            }
            if (File.Exists(target) || Directory.Exists(target))
            {
                if (warnings.Count < 200) warnings.Add(name + "：目标已存在");
                continue;
            }
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            hash.GetHashAndReset();
            long length = 0;
            using (var output = new FileStream(target, FileMode.CreateNew, FileAccess.Write, FileShare.None, 1024 * 1024))
            {
                if (slice.Decoded != null)
                {
                    output.Write(slice.Decoded);
                    hash.AppendData(slice.Decoded);
                    length = slice.Decoded.Length;
                }
                else
                {
                    source.Position = slice.Offset;
                    byte[] buffer = new byte[1024 * 1024];
                    long left = slice.Length;
                    while (left > 0)
                    {
                        int read = source.Read(buffer, 0, (int)Math.Min(buffer.Length, left));
                        if (read <= 0) throw new EndOfStreamException("XP3 条目被截断：" + name);
                        output.Write(buffer, 0, read);
                        hash.AppendData(buffer, 0, read);
                        left -= read;
                        length += read;
                    }
                }
            }
            total += length;
            files.Add(new
            {
                name,
                size = length,
                sha256 = Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant(),
                decoder = slice.Decoder
            });
        }
        string outcome = rejected.Count == 0 ? "completed" : "partial";
        var data = new
        {
            outcome,
            files = files.Count,
            bytes = total,
            entries = files,
            rejected,
            warnings,
            protection
        };
        Emit("extract", data);
        return 0;
    }

    private static int Fail(string command, string message)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["command"] = command,
            ["ok"] = false,
            ["exitCode"] = 1,
            ["error"] = new { type = "error", message },
            ["data"] = null
        };
        Console.WriteLine(JsonSerializer.Serialize(envelope, Json));
        return 1;
    }

    private static void Emit(string command, object data)
    {
        var envelope = new Dictionary<string, object?>
        {
            ["schemaVersion"] = 1,
            ["command"] = command,
            ["ok"] = true,
            ["exitCode"] = 0,
            ["error"] = null,
            ["data"] = data
        };
        Console.WriteLine(JsonSerializer.Serialize(envelope, Json));
    }
}
