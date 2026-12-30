using BlueBox.Core;
using System.Text;
using System.Text.RegularExpressions;

Console.InputEncoding = new UTF8Encoding(false);
Console.OutputEncoding = new UTF8Encoding(false);
try {
    var path = Console.ReadLine() ?? "";
    if (!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") ||
        (File.GetAttributes(path) & (FileAttributes.Directory|FileAttributes.ReparsePoint)) != 0)
        throw new InvalidDataException("需要本地普通文件");
    using var file = File.OpenRead(path);
    var token = CancellationToken.None;
    switch (args.Single()) {
        case "tlg":
            if (file.Length is < 12 or > 67108864) throw new InvalidDataException("TLG input size");
            byte[] input = new byte[file.Length];
            file.ReadExactly(input);
            var image = TlgImage.Decode(input);
            Console.OpenStandardOutput().Write(PgdPng.Encode(image));
            break;
        case "scan":
            var p = NscripterArchive.Probe(path, token);
            if (p.Count == 0 || p.Warning.Length > 0) throw new InvalidDataException(p.Warning);
            Console.WriteLine(p.Count);
            break;
        case "extract":
            var root = Environment.CurrentDirectory;
            if (Directory.EnumerateFileSystemEntries(root).Any()) throw new IOException("目标非空");
            var warnings = new List<string>();
            long size = 0;
            int count = 0;
            foreach (var e in NscripterArchive.Read(path,warnings,token)) {
                size = checked(size + (e.Bytes?.LongLength ?? e.Stored));
                if (size > 2147483648L || ++count > 100000) throw new InvalidDataException("展开超限");
                var name = SafeFiles.Child(root, e.Name);
                Directory.CreateDirectory(Path.GetDirectoryName(name)!);
                using var output = new FileStream(name, FileMode.CreateNew, FileAccess.Write, FileShare.None);
                if (e.Bytes != null) output.Write(e.Bytes);
                else {
                    file.Position = e.Offset;
                    long left = e.Stored;
                    var buf = new byte[(int)Math.Min(left,131072)];
                    while(left > 0) {
                        var n = file.Read(buf,0,(int)Math.Min(left,buf.Length));
                        if (n == 0) throw new EndOfStreamException();
                        output.Write(buf,0,n);
                        left -= n;
                    }
                }
            }
            if (warnings.Count != 0 || count == 0) throw new InvalidDataException("归档不完整");
            Console.WriteLine(count);
            break;
        default: throw new ArgumentException("未知动作");
    }
    return 0;
} catch (Exception e) {
    Console.Error.WriteLine(e.Message);
    return 1;
}
namespace BlueBox.Core {
    internal static class DataJson {
        public static readonly Encoding Japanese = CodePagesEncodingProvider.Instance.GetEncoding(932,EncoderFallback.ExceptionFallback,DecoderFallback.ExceptionFallback)!;
    }
    internal static class LegacyCompression { public const int MaxOutput = 67108864; }
    internal sealed record ResourceSlice(string Input,string Name,long Offset,long Stored,byte[]? Bytes,string Decoder) {
        public string? ArchiveMember {get;init;}
    }
    internal sealed class PackageCoverage {
        public bool DirectoryReadable,DirectoryIsPartial;
        public int DirectoryEntries,ContentEntries,RejectedEntries;
    }
    internal static class SafeFiles {
        internal static string Child(string root,string path) {
            foreach (var part in path.Split('/')) {
                if (part.Length == 0 || part.EndsWith('.') || part.EndsWith(' ') ||
                    part.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 ||
                    Regex.IsMatch(part,@"^(?:con|prn|aux|nul|conin\$|conout\$|com[0-9¹²³]|lpt[0-9¹²³]) *(?:\.|$)",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant))
                    throw new InvalidDataException("非法归档路径");
            }
            var full = Path.GetFullPath(path,root);
            if(!full.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("归档路径越界");
            return full;
        }
    }
    public static class PgdDecoder { public const int MaxPixels = 16777216; }
    public sealed class PgdRaster {
        public int Width, Height;
        public required byte[] Bgra;
        public string Variant = "";
    }
}
