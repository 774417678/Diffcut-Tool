// Read-only view of one resource directory. Only DCU reads cross the pipe.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text;
using Fsp;
using Fsp.Interop;
using FileInfo = Fsp.Interop.FileInfo;

sealed class UnityMount : FileSystemBase
{
    [DllImport("unity-reader.dll", CharSet=CharSet.Unicode, ExactSpelling=true)]
    static extern int RegisterArchive(string path, byte[] index, int length, ulong size);
    [DllImport("unity-reader.dll")]
    static extern int ReadArchive(int id, ulong offset, IntPtr buffer, int length);
    [DllImport("unity-reader.dll")]
    static extern void ReadStats([Out] ulong[] stats);
    readonly bool direct;
    sealed class Node
    {
        public string Name, Source;
        public FileInfo Info;
        public int Archive = -1;
        public List<Node> Children = new List<Node>();
    }

    readonly Dictionary<string, Node> nodes = new Dictionary<string, Node>(StringComparer.OrdinalIgnoreCase);
    readonly BinaryWriter requests = new BinaryWriter(Console.OpenStandardOutput());
    readonly BlockingCollection<byte[]> responses = new BlockingCollection<byte[]>(1);
    readonly byte[] security;
    ulong total;

    UnityMount(BinaryReader input)
    {
        string sid = WindowsIdentity.GetCurrent().User.Value;
        var descriptor = new RawSecurityDescriptor("O:" + sid + "G:SYD:P(A;;FRFX;;;SY)(A;;FRFX;;;" + sid + ")");
        security = new byte[descriptor.BinaryLength];
        descriptor.GetBinaryForm(security, 0);
        string source = ReadText(input);
        int count = input.ReadInt32();
        direct = count < 0;
        if (direct) count = -count;
        var archives = new Dictionary<string, Tuple<int, ulong>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < count; ++i)
        {
            string name = ReadText(input);
            ulong size = input.ReadUInt64();
            archives.Add(name, Tuple.Create(i, size));
            if (direct)
            {
                byte[] index = input.ReadBytes(input.ReadInt32());
                string path = Path.Combine(source, name.TrimStart('\\'));
                if (RegisterArchive(path, index, index.Length, size) != i)
                    throw new IOException("Invalid DCU read index");
            }
        }
        Add(new DirectoryInfo(source), @"\", archives);
        if (archives.Count != 0) throw new IOException("Missing archive");
    }

    static string ReadText(BinaryReader input)
    {
        return Encoding.UTF8.GetString(input.ReadBytes(input.ReadInt32()));
    }

    Node Add(FileSystemInfo file, string path, Dictionary<string, Tuple<int, ulong>> archives)
    {
        if ((file.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("Unexpected link");
        var node = new Node { Source = file.FullName, Name = file.Name };
        var directory = file as DirectoryInfo;
        if (directory != null)
        {
            node.Info.FileAttributes = (uint)FileAttributes.Directory;
            foreach (var child in directory.EnumerateFileSystemInfos())
                node.Children.Add(Add(child, Path.Combine(path, child.Name), archives));
            node.Children.Sort((a,b) => StringComparer.OrdinalIgnoreCase.Compare(a.Name, b.Name));
        }
        else
        {
            node.Info.FileAttributes = (uint)FileAttributes.ReadOnly;
            Tuple<int, ulong> entry;
            if (archives.TryGetValue(path, out entry))
            {
                archives.Remove(path);
                path = Path.ChangeExtension(path, null);
                node.Name = Path.GetFileName(path);
                node.Archive = entry.Item1;
                node.Info.FileSize = entry.Item2;
            }
            else node.Info.FileSize = (ulong)((System.IO.FileInfo)file).Length;
            node.Info.AllocationSize = (node.Info.FileSize + 4095) & ~4095UL;
            total += node.Info.AllocationSize;
        }
        node.Info.IndexNumber = (ulong)nodes.Count + 1;
        node.Info.CreationTime = node.Info.LastWriteTime = node.Info.LastAccessTime =
            node.Info.ChangeTime = (ulong)file.LastWriteTimeUtc.ToFileTimeUtc();
        nodes.Add(path, node);
        return node;
    }

    public override int GetVolumeInfo(out VolumeInfo info)
    {
        info = new VolumeInfo { TotalSize = total, FreeSize = 0 };
        info.SetVolumeLabel("Diffcut");
        return STATUS_SUCCESS;
    }

    public override int GetSecurityByName(string name, out uint attributes, ref byte[] descriptor)
    {
        Node node;
        nodes.TryGetValue(name, out node);
        attributes = node == null ? 0 : node.Info.FileAttributes;
        if (node == null) return STATUS_OBJECT_NAME_NOT_FOUND;
        if (descriptor != null) descriptor = security;
        return STATUS_SUCCESS;
    }

    public override int GetSecurity(object file, object handle, ref byte[] descriptor)
    {
        descriptor = security;
        return STATUS_SUCCESS;
    }

    public override int Open(string name, uint options, uint access, out object file,
        out object handle, out FileInfo info, out string normalized)
    {
        Node node;
        nodes.TryGetValue(name, out node);
        normalized = null;
        file = node;
        handle = null;
        info = node == null ? new FileInfo() : node.Info;
        if (node == null) return STATUS_OBJECT_NAME_NOT_FOUND;
        if (node.Archive < 0 && info.FileAttributes == (uint)FileAttributes.ReadOnly)
            handle = File.OpenRead(node.Source);
        return STATUS_SUCCESS;
    }

    public override void Close(object file, object handle)
    {
        if (handle != null) ((FileStream)handle).Dispose();
    }

    public override int GetFileInfo(object file, object handle, out FileInfo info)
    {
        info = ((Node)file).Info;
        return STATUS_SUCCESS;
    }

    public override bool ReadDirectoryEntry(object file, object handle, string pattern, string marker,
        ref object context, out string name, out FileInfo info)
    {
        var children = ((Node)file).Children;
        int index = context == null ? 0 : (int)context;
        while (index < children.Count)
        {
            var child = children[index++];
            if (marker != null && StringComparer.OrdinalIgnoreCase.Compare(child.Name, marker) <= 0) continue;
            context = index;
            name = child.Name;
            info = child.Info;
            return true;
        }
        name = null;
        info = new FileInfo();
        return false;
    }

    public override int Read(object file, object handle, IntPtr buffer, ulong offset, uint length, out uint transferred)
    {
        var node = (Node)file;
        transferred = 0;
        if (offset >= node.Info.FileSize) return STATUS_END_OF_FILE;
        int count = (int)Math.Min(node.Info.FileSize - offset, length);
        byte[] data;
        if (node.Archive >= 0)
        {
            if (direct)
            {
                if (ReadArchive(node.Archive, offset, buffer, count) == 0)
                    return STATUS_IO_DEVICE_ERROR;
                transferred = (uint)count;
                return STATUS_SUCCESS;
            }
            // Keep request/reply pairs atomic across concurrent WinFsp callbacks.
            lock (requests)
            {
                requests.Write(node.Archive);
                requests.Write(offset);
                requests.Write(count);
                requests.Flush();
                if (!responses.TryTake(out data, -1) || data.Length != count)
                    return STATUS_IO_DEVICE_ERROR;
            }
        }
        else
        {
            var stream = (FileStream)handle;
            data = new byte[count];
            lock (stream)
            {
                stream.Position = (long)offset;
                int done = 0;
                while (done < count)
                {
                    int n = stream.Read(data, done, count - done);
                    if (n == 0) return STATUS_IO_DEVICE_ERROR;
                    done += n;
                }
            }
        }
        Marshal.Copy(data, 0, buffer, count);
        transferred = (uint)count;
        return STATUS_SUCCESS;
    }

    static void Main(string[] args)
    {
        var input = new BinaryReader(Console.OpenStandardInput());
        string mount = ReadText(input);
        var fs = new UnityMount(input);
        using (var host = new FileSystemHost(fs))
        {
            host.SectorSize = 512;
            host.SectorsPerAllocationUnit = 8;
            host.CasePreservedNames = true;
            host.UnicodeOnDisk = true;
            host.FileSystemName = "Diffcut";
            // The published view is immutable until unmount. Allow Windows to
            // keep clean pages across repeated LoadFromFile/Unload cycles.
            host.FileInfoTimeout = fs.direct ? UInt32.MaxValue : 1000;
            int status = host.Mount(mount, null, false, 0);
            if (status < 0) throw new IOException("Mount failed: " + status.ToString("X8"));
            fs.requests.Write(-1);
            fs.requests.Flush();
            try
            {
                while (true)
                {
                    int length = input.ReadInt32();
                    fs.responses.Add(input.ReadBytes(length));
                }
            }
            catch (EndOfStreamException) { }
            finally
            {
                fs.responses.CompleteAdding();
                host.Unmount();
                if (fs.direct)
                {
                    var stats = new ulong[8];
                    ReadStats(stats);
                    foreach (var value in stats) fs.requests.Write(value);
                    fs.requests.Flush();
                }
            }
        }
    }
}
