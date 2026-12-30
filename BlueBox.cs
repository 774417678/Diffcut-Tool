using System;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Collections.Generic;
using System.Windows.Forms;
using System.Threading.Tasks;

// Adapted from BlueBox v1.2.5 AvgScenario.ImageUses and AvgImageRoles (MIT).
internal class BlueBoxIndex {
    readonly Dictionary<string,HashSet<string>> roles=new Dictionary<string,HashSet<string>>();
    readonly Dictionary<string,string> families=new Dictionary<string,string>();
    static string Family(string stem) {
        return Regex.Match(stem,@"^((?:CG|FG)[A-Z]+)\d").Groups[1].Value;
    }
    void ReadScene(string path) {
        using(var stream=File.OpenRead(path)) {
            if(stream.Length<99 || stream.Length>67108864)return;
            var bytes=new BinaryReader(stream).ReadBytes((int)stream.Length);
            if(bytes.Length<99 || Encoding.ASCII.GetString(bytes,0,5)!="TPC32")return;
            int count=BitConverter.ToInt32(bytes,24);
            if(count<0 || count>(bytes.Length-99)/4)return;
            int start=99+4*count;
            string data=Encoding.GetEncoding(28591).GetString(bytes,start,bytes.Length-start);
            foreach(Match m in Regex.Matches(data,@"(?=(?:\x0b\x24[\x01\x02]\x12\x2c\x03\x02(?<fg>\w{1,80})\x00|\x59\x01\xa4\x06(?<cg>\w{1,80})\x00|\x0b\x05(?<cg>\w{1,80})\x00\x2a\x03\x6d\x01))",RegexOptions.ECMAScript)) {
                bool portrait=m.Groups["fg"].Success;
                string key=m.Groups[portrait?"fg":"cg"].Value.ToUpperInvariant();
                if(!roles.ContainsKey(key))roles[key]=new HashSet<string>();
                roles[key].Add(portrait?"立绘":"CG");
            }
        }
    }
    string Classify(string file) {
        string stem=Path.GetFileNameWithoutExtension(file).ToUpperInvariant();
        HashSet<string> found;
        string role;
        bool direct=roles.TryGetValue(stem,out found);
        if(direct)role=found.Count==1?found.First():"";
        else if(!families.TryGetValue(Family(stem),out role))return "其他图像";
        using(var stream=File.OpenRead(file)) {
            byte[] h=new BinaryReader(stream).ReadBytes(32);
            if(h.Length!=32 || !Regex.IsMatch(Encoding.ASCII.GetString(h,0,5),"^PDT1[01]$") ||
                BitConverter.ToUInt32(h,8)!=stream.Length || BitConverter.ToInt32(h,12)<=0 ||
                BitConverter.ToInt32(h,16)<=0)return "表头无效";
            int mask=BitConverter.ToInt32(h,28);
            if(mask<0 || mask>0 && (mask<32 || mask>=stream.Length))return "蒙版无效";
            if(role=="立绘" && mask>0 || role=="CG" && mask==0)return direct?role:role+"候选";
            return "证据冲突";
        }
    }
    static IEnumerable<string> Files(string root) {
        if((File.GetAttributes(root)&FileAttributes.ReparsePoint)!=0)yield break;
        foreach(string path in Directory.EnumerateFileSystemEntries(root)) {
            var attr=File.GetAttributes(path);
            if((attr&FileAttributes.ReparsePoint)!=0)continue;
            if((attr&FileAttributes.Directory)==0)yield return path;
            else foreach(string child in Files(path))yield return child;
        }
    }
    internal int Run(string root,string output) {
        var paths=Files(root).ToList();
        foreach(string path in paths.Where(p=>Regex.IsMatch(Path.GetFileName(p),@"^SEEN\d+\.TXT$",RegexOptions.IgnoreCase)))ReadScene(path);
        foreach(var group in roles.GroupBy(pair=>Family(pair.Key))) {
            var distinct=group.SelectMany(pair=>pair.Value).Distinct().ToArray();
            if(group.Key.Length>0 && group.Count()>=3 && distinct.Length==1)families[group.Key]=distinct[0];
        }
        var lines=new List<string>{"类别\t相对路径"};
        foreach(string file in paths.Where(p=>Path.GetExtension(p).Equals(".pdt",StringComparison.OrdinalIgnoreCase)))
            lines.Add(Classify(file)+"\t"+file.Substring(root.Length).TrimStart('\\'));
        if(lines.Count>1)File.WriteAllLines(output,lines,Encoding.UTF8);
        return lines.Count-1;
    }
}
public partial class Library {
    protected override bool ProcessCmdKey(ref Message msg,Keys key) {
        if(key!=(Keys.Control|Keys.Shift|Keys.B))return base.ProcessCmdKey(ref msg,key);
        BrowseImages();
        return true;
    }
    internal async void BrowseImages() {
        using(var picker=new FolderBrowserDialog{Description="选择包含 SEEN 剧本和 PDT 图像的项目目录",ShowNewFolderButton=false})
        using(var save=new SaveFileDialog{Filter="TSV 文件|*.tsv",FileName="BlueBox.tsv",CreatePrompt=false}) {
            if(picker.ShowDialog(this)!=DialogResult.OK || save.ShowDialog(this)!=DialogResult.OK)return;
            try {
                int count=await Task.Run(()=>new BlueBoxIndex().Run(picker.SelectedPath,save.FileName));
                MessageBox.Show(count==0?"没有找到 PDT 文件":"已记录 "+count+" 张图像");
            } catch(Exception ex) { MessageBox.Show(ex.Message); }
        }
    }
}
