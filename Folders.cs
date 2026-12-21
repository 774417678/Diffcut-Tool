using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

public partial class Library {
    static bool Auxiliary(string path) {
        var file=Path.GetFileNameWithoutExtension(path);
        return new[]{"unitycrashhandler","unins","setup","crashreport","dxsetup","vc_redist","vcredist","notification_helper","crashpad_handler","installshield"}
            .Any(x=>file.StartsWith(x,StringComparison.OrdinalIgnoreCase));
    }
    static bool SkipChild(string dir) {
        string name=Path.GetFileName(dir);
        return name.StartsWith(".") || name.EndsWith("_Data",StringComparison.OrdinalIgnoreCase)
            || new[]{"node_modules","redist","_CommonRedist","__MACOSX","MonoBleedingEdge","locales","swiftshader","System Volume Information"}.Contains(name,Paths);
    }
    static IEnumerable<string> Discover(string root,int budget) {
        var pending=new Queue<Tuple<string,int>>();
        pending.Enqueue(Tuple.Create(root,0));
        int visited=0;
        while(pending.Count!=0 && ++visited<=budget) {
            var next=pending.Dequeue();string dir=next.Item1;
            string exe=null;
            try {
                if(Linked(dir))continue;
                exe=LibraryEntry(dir);
                if(exe!=null && Auxiliary(exe) && !File.Exists(Path.Combine(dir,".diffcut-entry")))exe=null;
                if(exe==null && (File.Exists(Path.Combine(dir,Game.Marker)) || File.Exists(Path.Combine(dir,".diffcut-entry"))))continue;
                if(exe==null && next.Item2<8) {
                    foreach(var child in Directory.EnumerateDirectories(dir).Where(p=>!SkipChild(p)).Take(Math.Max(0,budget-visited-pending.Count)).OrderBy(p=>p,Paths))
                        pending.Enqueue(Tuple.Create(child,next.Item2+1));
                }
            } catch(UnauthorizedAccessException){continue;} catch(IOException){continue;} catch(ArgumentException){continue;}
            if(exe!=null)yield return exe;
        }
    }
    static bool InsideLibrary(string game) {
        var root=GameFolder;
        if(Paths.Equals(root,game) || !ContainsPath(root,game))return false;
        for(var dir=new DirectoryInfo(game);dir!=null;dir=dir.Parent) {
            if(!dir.Exists || Linked(dir.FullName))return false;
            if(Paths.Equals(dir.FullName,root))return true;
        }
        return false;
    }
    static void OpenFolder(string path) {
        if(!Directory.Exists(path))throw new DirectoryNotFoundException(path);
        using(var current=System.Diagnostics.Process.GetCurrentProcess()) {
            if(NwDiagnostics.IsLowIntegrity(current)) {
                // Windows blocks low-integrity clients from controlling desktop Explorer.
                // Do not repeatedly spawn a broken low-integrity copy of explorer.exe.
                BrowseLocal(path,true);return;
            }
        }
        try {
            using(var shell=System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(path) {
                Verb="open",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory
            })) { }
        } catch(System.ComponentModel.Win32Exception) {BrowseLocal(path,false);}
    }
    static void BrowseLocal(string path,bool low) {
        using(var dialog=new Form {Text="文件夹 · Diffcut Tool",Width=760,Height=485,StartPosition=FormStartPosition.CenterParent,Font=Ink.Type(14)}) {
            var t=new Ink(Ink.Dark(storage.theme));
            var address=new TextBox {ReadOnly=true,BorderStyle=BorderStyle.FixedSingle,Tag="input"};
            var items=new ListBox {IntegralHeight=false,BorderStyle=BorderStyle.None};
            var note=new Label {Text=low?"当前为低完整性，已使用内置浏览。要打开系统资源管理器，请从普通目录启动。":"系统资源管理器不可用。双击浏览子文件夹或复制路径。"};
            Action<string> load=delegate(string next) {
                try {
                    if(Linked(next))throw new IOException("不支持链接目录。");
                    var names=Directory.GetDirectories(next).OrderBy(p=>p,Paths).Select(p=>Path.GetFileName(p)+"\\")
                        .Concat(Directory.GetFiles(next).OrderBy(p=>p,Paths).Select(p=>Path.GetFileName(p))).ToArray();
                    address.Text=next;items.BeginUpdate();items.Items.Clear();items.Items.AddRange(names);items.EndUpdate();
                } catch(Exception ex){MessageBox.Show(dialog,ex.Message);}
            };
            items.MouseDoubleClick+=(s,e)=>{
                if(items.IndexFromPoint(e.Location)<0)return;
                var name=items.SelectedItem as string;
                if(name!=null && name.EndsWith("\\"))load(Path.Combine(address.Text,name.TrimEnd('\\')));
            };
            var up=new TileButton("上一级","normal",null,()=>{if(!Paths.Equals(address.Text,path))load(Path.GetDirectoryName(address.Text));});
            var copy=new TileButton("复制路径","primary",null,()=>{
                try {Clipboard.SetText(items.SelectedIndex<0?address.Text:Path.Combine(address.Text,(string)items.SelectedItem));}
                catch(ExternalException){address.Focus();address.SelectAll();}
            });
            note.SetBounds(18,12,700,28);address.SetBounds(18,50,590,28);up.SetBounds(618,43,102,38);
            items.SetBounds(18,92,702,279);copy.SetBounds(593,388,127,40);
            items.Anchor=AnchorStyles.Top|AnchorStyles.Bottom|AnchorStyles.Left|AnchorStyles.Right;
            copy.Anchor=AnchorStyles.Right|AnchorStyles.Bottom;dialog.MinimumSize=dialog.Size;
            dialog.Controls.AddRange(new Control[]{note,address,items,up,copy});t.Apply(dialog);load(path);dialog.ShowDialog(Form.ActiveForm);
        }
    }
}
