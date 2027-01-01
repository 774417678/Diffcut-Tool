using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows.Forms;

public partial class Library {
    Button shortcut;
    const string LaunchUsage="用法：Diffcut Tool.exe --launch [游戏目录] [--translation 译表.json]";

    internal static int LaunchFromCommandLine(string[] args) {
        if(args.Length==0 || args[0]!="--launch")throw new ArgumentException(LaunchUsage);
        string directory=null, dictionary=null, entry=null;
        for(int i=1;i<args.Length;i++) {
            string arg=args[i];
            if(arg=="--translation" || arg=="--entry") {
                if(++i>=args.Length || String.IsNullOrWhiteSpace(args[i]) || args[i].StartsWith("--",StringComparison.Ordinal))throw new ArgumentException(LaunchUsage);
                if(arg=="--translation" && dictionary==null)dictionary=args[i];
                else if(arg=="--entry" && entry==null)entry=args[i];
                else throw new ArgumentException(LaunchUsage);
            } else if(!arg.StartsWith("-",StringComparison.Ordinal) && !String.IsNullOrWhiteSpace(arg) && directory==null)directory=arg;
            else throw new ArgumentException(LaunchUsage);
        }
        var game=ResolveDirectGame(directory??Environment.CurrentDirectory,entry);
        bool rpg=game.engine=="MV" || game.engine=="MZ";
        if(dictionary!=null && (!rpg || game.kind=="RVF"))throw new IOException("译表参数仅支持普通 RPG Maker MV/MZ 启动方式。");
        if(game.kind=="Kiri LZ4") {
            RunWorker("rpg/kirikiri.py",new {action="launch",root=game.Root,exe=Path.GetFileName(game.exe)},null).GetAwaiter().GetResult();
            return 0;
        }
        if(game.kind=="RGSS") {
            RunWorker("rpg/delta.py",new {action="rgss-launch",root=game.Root,exe=Path.GetFileName(game.exe)},null).GetAwaiter().GetResult();
            return 0;
        }
        string key=null;
        if(game.Shared) {
            storage=StoragePaths.Load();
            key=game.RuntimeKey();
            RunWorker("rpg/nw_runtime.py",new { root=game.Root,key },null).GetAwaiter().GetResult();
        }
        if(dictionary!=null) {
            string source=Path.GetFullPath(Path.IsPathRooted(dictionary)?dictionary:Path.Combine(game.Root,dictionary));
            RunWorker("rpg/translation.py",new { root=game.Root,engine=game.engine,action="import",source },null).GetAwaiter().GetResult();
        }
        var settings=(game.UsesDeltaLoader || game.UsesWebPCompensation)?StoragePaths.Load():new StoragePaths();
        using(var child=game.Launch(key,settings.deltaWorkers,settings.deltaDirect,settings.webpCompensation,settings.deltaReuse)) {
            if(game.SharedGodot || game.kind=="RVF" || game.kind=="Unity Delta") { child.WaitForExit(); return child.ExitCode; }
        }
        return 0;
    }

    internal static Game ResolveDirectGame(string directory,string entry) {
        var root=new DirectoryInfo(directory);
        for(var dir=root;dir!=null;dir=dir.Parent)
            if(!dir.Exists || Linked(dir.FullName) || dir.Name.StartsWith(".dt-",StringComparison.OrdinalIgnoreCase))throw new IOException("请选择实际游戏目录，不支持链接或暂存目录："+root.FullName);
        string exe;
        if(entry==null) {
            foreach(var name in new[]{Game.Marker,".diffcut-entry"}) {
                var file=Path.Combine(root.FullName,name);
                if(File.Exists(file) && (Linked(file) || new FileInfo(file).Length>1024))throw new IOException("游戏入口记录无效："+name);
            }
            exe=LibraryEntry(root.FullName);
            if(File.Exists(Path.Combine(root.FullName,Game.Marker)) && (exe==null || !Paths.Equals(Path.GetFileName(exe),Game.Marker)))throw new IOException("公共运行库入口不完整。");
        } else {
            if(entry.IndexOfAny(Path.GetInvalidFileNameChars())>=0 || !(entry.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || Paths.Equals(entry,Game.Marker)))throw new IOException("启动入口必须是游戏目录内的文件名。");
            exe=Path.Combine(root.FullName,entry);
        }
        if(exe==null || !File.Exists(exe) || Linked(exe))throw new IOException("没有找到可用的游戏入口："+root.FullName);
        if(Paths.Equals(exe,LanHost.Original))throw new IOException("当前目录是工具目录，不是游戏目录。");
        return Game.Read(exe);
    }

    internal static string WriteLaunchShortcut(Game game,string tool) {
        if(!Paths.Equals(ResolveDirectGame(game.Root,Path.GetFileName(game.exe)).exe,game.exe))throw new IOException("游戏入口已发生变化。");
        // Keep an absolute game path for shortcuts moved out of the folder. If that
        // path is gone, allow the script to travel together with its game instead.
        string entry=Path.GetFileName(game.exe).Replace("%","%%");
        string root=game.Root.TrimEnd('\\')+"\\.";
        string body="@echo off\r\nsetlocal DisableDelayedExpansion\r\nchcp 65001 >nul\r\nset \"game="+root.Replace("%","%%")+"\"\r\nif not exist \"%game%\" if exist \"%~dp0"+entry+"\" set \"game=%~dp0.\"\r\nstart \"\" \""+tool.Replace("%","%%")+"\" --launch \"%game%\" --entry \""+entry+"\"\r\n";
        var invalid=Path.GetInvalidFileNameChars();
        string title=new string(game.name.Select(c=>Array.IndexOf(invalid,c)>=0?'_':c).ToArray()).Trim().TrimEnd('.',' ');
        if(title.Length>200)title=title.Substring(0,Char.IsHighSurrogate(title[199])?199:200);
        if(title.Length==0)title="游戏";
        string stem=title+"快捷启动";
        // Device names are reserved even with additional dot-separated extensions.
        if(System.Text.RegularExpressions.Regex.IsMatch(stem.Split('.')[0].TrimEnd(' '),@"\A(?:CON|PRN|AUX|NUL|COM[0-9¹²³]|LPT[0-9¹²³])\z",System.Text.RegularExpressions.RegexOptions.IgnoreCase))stem="_"+stem;
        string path=Path.Combine(game.Root,stem+".cmd");
        for(int n=2;File.Exists(path) || Directory.Exists(path);n++)path=Path.Combine(game.Root,stem+" ("+n+").cmd");
        using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None))
        using(var writer=new StreamWriter(file,new UTF8Encoding(false)))writer.Write(body);
        return path;
    }

    void CreateLaunchShortcut() {
        var game=list.SelectedItem as Game;
        if(game==null || !shortcut.Enabled)return;
        if(!InsideLibrary(game.Root))throw new IOException("游戏目录已变化，请重新选择。");
        string path=WriteLaunchShortcut(game,LanHost.Original);
        Append("已生成快捷启动方式  "+path);
        MessageBox.Show(this,"已保存到游戏目录："+Path.GetFileName(path)+"\r\n\r\n双击即可启动游戏，不打开游戏库窗口。可以单独移动脚本；移动游戏时请将脚本一起移动。若移动工具，或分别移动了游戏和脚本，请重新生成。",Text,MessageBoxButtons.OK,MessageBoxIcon.Information);
    }
}
