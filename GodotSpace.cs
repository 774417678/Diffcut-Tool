using System;
using System.IO;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Security.Cryptography;
using System.Collections.Generic;
internal static class GodotSpace {
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,SetLastError=true)]
    static extern uint GetCompressedFileSizeW(string path,out uint high);
    internal static long Actual(string file) {
        uint high;
        uint low=GetCompressedFileSizeW(file,out high);
        if(low==uint.MaxValue && Marshal.GetLastWin32Error()!=0)throw new IOException("读取文件占用失败："+file);
        return (long)high<<32 | (long)low;
    }
    internal static bool Project(string path) {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)return false;
        return Directory.Exists(Path.Combine(path,".godot")) &&
            (File.Exists(Path.Combine(path,"project.godot"))||File.Exists(Path.Combine(path,"project.binary")));
    }
    internal static HashSet<string> Extras(string root) {
        var set=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach(var path in Directory.GetDirectories(root))if(Project(path))set.Add(path);
        return set;
    }
}
