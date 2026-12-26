using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

// Library metadata only. Display text is never used as a path or command.
internal static class GameNames {
    const string Folder=".dt-names";
    internal const int Limit=120;
    static readonly UTF8Encoding Utf8=new UTF8Encoding(false,true);
    static bool Link(string path) {return (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0;}
    static bool Valid(string value) {return value.Length<=Limit && !value.Any(Char.IsControl);}
    static string FileName(string root,Game game) {return GameArt.LibraryKey(root,game)+".txt";}
    internal static void Load(string root,List<Game> games) {
        string dir=Path.Combine(root,Folder);
        try {
            if(!Directory.Exists(dir) || Link(dir))return;
            var names=new HashSet<string>(Directory.GetFiles(dir,"*.txt").Select(Path.GetFileName),StringComparer.OrdinalIgnoreCase);
            foreach(var game in games) {
                var key=FileName(root,game);
                if(!names.Contains(key))continue;
                try {
                    var file=Path.Combine(dir,key);
                    if(Link(file) || new FileInfo(file).Length>Limit*4)continue;
                    string title=File.ReadAllText(file,Utf8).Trim();
                    if(title.Length!=0 && Valid(title))game.name=title;
                } catch(IOException){} catch(UnauthorizedAccessException){} catch(DecoderFallbackException){}
            }
        } catch(IOException){} catch(UnauthorizedAccessException){}
    }
    internal static void Save(string root,Game game,string title) {
        title=title.Trim();
        if(!Valid(title))throw new IOException("请输入不超过 120 个字符的单行名称。");
        var dir=Path.Combine(root,Folder);var file=Path.Combine(dir,FileName(root,game));
        bool reset=title.Length==0 || title==Path.GetFileName(game.Root);
        if(reset && !Directory.Exists(dir))return;
        Directory.CreateDirectory(dir);
        if(Link(dir) || (File.Exists(file) && Link(file)))throw new IOException("名称目录或文件不能是链接。");
        if(reset){File.Delete(file);return;}
        var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))
            using(var writer=new StreamWriter(stream,Utf8))writer.Write(title);
            if(File.Exists(file))File.Replace(temp,file,null);else File.Move(temp,file);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

public partial class Library {
    readonly ContextMenuStrip gameMenu=new ContextMenuStrip();
    TileButton renameGame;
    bool MatchesSearch(Game g) {
        return (g.DisplayName+" "+g.engine+" "+g.DisplayKind+" "+g.kind).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0 ||
            Path.GetFileName(g.Root).IndexOf(search.Text,StringComparison.OrdinalIgnoreCase)>=0;
    }
    void EditGameName() {
        var game=list.SelectedItem as Game;
        if(game==null)return;
        var original=Path.GetFileName(game.Root);
        using(var d=new Form {Text="修改游戏名称",Name="GameNameDialog",ClientSize=new Size(460,204),Font=Font,
            AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false}) {
            var path=new Label {Text="文件夹："+original,UseMnemonic=false,AutoEllipsis=true,Tag="accent"};
            var input=new TextBox {Name="GameName",Text=game.name,MaxLength=GameNames.Limit,Tag="input"};
            var note=new Label {Text="只改游戏库显示名，不改实际路径。留空保存可恢复文件夹名。",Tag="dim"};
            var reset=new TileButton("恢复默认","normal",null,()=>{input.Text=original;input.Focus();input.SelectAll();});
            var cancel=new TileButton("取消","quiet",null,()=>d.DialogResult=DialogResult.Cancel);
            var save=new TileButton("保存名称","primary",null,()=>d.DialogResult=DialogResult.OK);
            path.SetBounds(22,20,416,25);input.SetBounds(22,55,416,30);note.SetBounds(22,94,424,26);
            reset.SetBounds(22,142,106,40);cancel.SetBounds(242,142,84,40);save.SetBounds(334,142,104,40);
            d.Controls.AddRange(new Control[]{input,path,note,reset,cancel,save});d.AcceptButton=save;d.CancelButton=cancel;
            d.HandleCreated+=(s,e)=>ink.Apply(d);d.Shown+=(s,e)=>{input.Focus();input.SelectAll();};
            if(d.ShowDialog(this)!=DialogResult.OK)return;
            if(!ValidSelectedFolder(game.Root) || !File.Exists(game.exe) || Linked(game.exe))throw new IOException("游戏目录已变化，请重新选择。");
            string title=input.Text.Trim();
            GameNames.Save(GameFolder,game,title);
            scanVersion++; // Discard any scan that read the previous name.
            var current=(Game)list.SelectedItem;
            current.name=title.Length==0?original:title;
            if(!MatchesSearch(current))search.Clear();else DrawLibrary();
            Append("游戏库名称："+current.name+"  ·  文件夹："+original);
        }
    }
}
