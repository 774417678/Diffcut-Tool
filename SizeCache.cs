using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Globalization;
using System.Collections.Generic;
using System.Security.Cryptography;
using System.Threading.Tasks;

// UI owns the index. Only immutable snapshots go to the background writer.
// Do not rewrite .diffcut-size.txt: its original/import values are the baseline.
internal sealed class SizeCache {
    const int Limit=512;
    readonly Dictionary<string,DiskLayer.Stats> data=new Dictionary<string,DiskLayer.Stats>();
    readonly string file;
    internal Task Pending=Task.FromResult(0);
    static string Hash(string name){
        using(var h=SHA256.Create())return Convert.ToBase64String(h.ComputeHash(Encoding.UTF8.GetBytes(name))).Replace('/','_');
    }
    internal static string Key(Game game){
        return Hash(game.exe.ToUpperInvariant()+"\n"+game.OriginalBytes+"\n"+game.PackedBytes);
    }
    internal SizeCache(string directory,string install){
        file=Path.Combine(directory,"sizes-v1-"+Hash(install.ToUpperInvariant())+".txt");
        try {
            var info=new FileInfo(file);
            if(!info.Exists || info.Length>131072)return;
            foreach(var line in File.ReadLines(file)){
                var p=line.Split(' ');
                long logical,actual;int ntfs,lzx;
                if(p.Length!=5 || p[0].Length!=44 ||
                   !long.TryParse(p[1],out logical)||logical<0 ||
                   !long.TryParse(p[2],out actual)||actual<0 ||
                   !int.TryParse(p[3],out ntfs)||ntfs<0 ||
                   !int.TryParse(p[4],out lzx)||lzx<0)continue;
                data[p[0]]=new DiskLayer.Stats{Logical=logical,Actual=actual,Ntfs=ntfs,Lzx=lzx};
                if(data.Count>=Limit)break;
            }
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
    }
    internal DiskLayer.Stats Get(string key){
        DiskLayer.Stats t;return data.TryGetValue(key,out t)?t:null;
    }
    internal void Put(string key,DiskLayer.Stats value){
        var old=Get(key);
        if(old!=null && old.Logical==value.Logical && old.Actual==value.Actual &&
           old.Ntfs==value.Ntfs && old.Lzx==value.Lzx)return;
        if(old==null && data.Count>=Limit)data.Remove(data.Keys.First());
        data[key]=value;
        var copy=data.ToArray();
        Pending=Pending.ContinueWith(_=>Write(copy),TaskScheduler.Default);
    }
    void Write(KeyValuePair<string,DiskLayer.Stats>[] snapshot){
        var tmp=file+"."+Guid.NewGuid().ToString("N")+".tmp";
        try{
            Directory.CreateDirectory(Path.GetDirectoryName(file));
            using(var writer=new StreamWriter(tmp,false,new UTF8Encoding(false))){
                foreach(var item in snapshot){
                    var t=item.Value;
                    writer.WriteLine(String.Format(CultureInfo.InvariantCulture,"{0} {1} {2} {3} {4}",item.Key,t.Logical,t.Actual,t.Ntfs,t.Lzx));
                }
            }
            if(File.Exists(file))File.Replace(tmp,file,null);else File.Move(tmp,file);
        }catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}
        finally{try{if(File.Exists(tmp))File.Delete(tmp);}catch(IOException){}catch(UnauthorizedAccessException){}catch(System.Security.SecurityException){}}
    }
}
