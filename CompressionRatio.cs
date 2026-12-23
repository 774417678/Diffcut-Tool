using System;
using System.Drawing;
using System.Globalization;
using System.IO;
using System.Threading;

internal static class CompressionRatio {
    const string Record=".diffcut-size.txt";
    internal static long TryMeasure(string root,CancellationToken token) {
        try {return Measure(root,token);}
        catch(IOException) {return 0;} catch(UnauthorizedAccessException) {return 0;}
    }
    static long Measure(string root,CancellationToken token) {
        token.ThrowIfCancellationRequested();
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)return 0;
        long total=0;
        foreach(var path in Directory.EnumerateFileSystemEntries(root)) {
            token.ThrowIfCancellationRequested();
            var name=Path.GetFileName(path);
            if(name==Record || name==".delta-user" || name==".rvf-user")continue;
            var attr=File.GetAttributes(path);
            if((attr&FileAttributes.ReparsePoint)!=0)continue;
            total=checked(total+((attr&FileAttributes.Directory)!=0?Measure(path,token):new FileInfo(path).Length));
        }
        return total;
    }
    internal static void Save(string root,long before,long after) {
        if(before<=0 || after<=0)return;
        var path=Path.Combine(root,Record);
        if(File.Exists(path)||Directory.Exists(path))return;
        using(var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(stream))writer.WriteLine(before.ToString(CultureInfo.InvariantCulture)+" "+after.ToString(CultureInfo.InvariantCulture));
    }
    internal static double? Read(string root) {
        try {
            var path=Path.Combine(root,Record);
            var f=new FileInfo(path);
            if(!f.Exists || f.Length>80 || (f.Attributes&FileAttributes.ReparsePoint)!=0)return null;
            var fields=File.ReadAllText(path).Trim().Split(' ');
            long before,after;
            if(fields.Length!=2 || !long.TryParse(fields[0],NumberStyles.None,CultureInfo.InvariantCulture,out before)
                || !long.TryParse(fields[1],NumberStyles.None,CultureInfo.InvariantCulture,out after) || before<=0 || after<=0)return null;
            return (double)after/before*100;
        } catch(IOException) {return null;} catch(UnauthorizedAccessException) {return null;}
    }
    internal static Color Tint(double percent) {
        var green=Color.FromArgb(69,212,142);var yellow=Color.FromArgb(253,208,85);var red=Color.FromArgb(250,92,109);
        var p=Math.Min(100,Math.Max(50,percent));
        var from=p<75?green:yellow;var to=p<75?yellow:red;var t=(p<75?p-50:p-75)/25;
        return Color.FromArgb((int)Math.Round(from.R+(to.R-from.R)*t),(int)Math.Round(from.G+(to.G-from.G)*t),(int)Math.Round(from.B+(to.B-from.B)*t));
    }
}
