using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Windows.Forms;

// Consume both right-button messages so the native list cannot collapse a selection.
internal sealed class GameList : ListBox {
    internal Action<Point> OpenMenu;
    protected override void WndProc(ref Message m) {
        if(m.Msg==0x204 || m.Msg==0x205) {
            var point=new Point(unchecked((int)m.LParam.ToInt64()));
            int index=IndexFromPoint(point);
            if(index<0)return;
            if(m.Msg==0x204) {
                Focus();
                if(!GetSelected(index)) { ClearSelected();SetSelected(index,true); }
            } else if(GetSelected(index) && OpenMenu!=null)OpenMenu(point);
            return;
        }
        base.WndProc(ref m);
    }
}

public partial class Library {
    bool changingSelection;
    TileButton selectAll,invertSelection,bulkExport,bulkDelete,releaseNtfs;
    Game[] SelectedGames() {return list.SelectedItems.Cast<Game>().ToArray();}

    void BuildLibraryActions() {
        list.SelectionMode=SelectionMode.MultiExtended;
        selectAll=ButtonAt("全选",198,90,60,()=>SelectGames(false),"active",null,32);
        invertSelection=ButtonAt("反选",264,90,60,()=>SelectGames(true),"active",null,32);
        selectAll.OnPaper=invertSelection.OnPaper=true;
        bulkExport=ButtonAt("批量导出",381,218,130,ExportGame,"primary",null,44);
        bulkDelete=ButtonAt("批量删除",522,218,130,DeleteGames,"normal",null,44);
        var rename=gameMenu.Items.Add("修改名称",null,(s,e)=>renameGame.PerformClick());
        var icon=gameMenu.Items.Add("更换图标",null,(s,e)=>editArt.PerformClick());
        var divider=new ToolStripSeparator();
        gameMenu.Items.Add(divider);
        var dcpKey=gameMenu.Items.Add("提取 DCP 密钥",null,(s,e)=>ExtractDcpKey());
        var save=gameMenu.Items.Add("导出游戏",null,(s,e)=>ExportGame());
        var remove=gameMenu.Items.Add("删除游戏",null,(s,e)=>DeleteGames());
        list.OpenMenu=point=>{
            bool multi=list.SelectedIndices.Count>1;
            rename.Visible=icon.Visible=divider.Visible=!multi;
            var selected=list.SelectedItem as Game;
            bool dcp=!multi && DcpMainPath(selected)!=null;
            dcpKey.Visible=dcp;
            dcpKey.Enabled=!busy && launching==0 && dcp;
            save.Text=multi?"批量导出":"导出游戏";
            remove.Text=multi?"批量删除":"删除游戏";
            save.Enabled=remove.Enabled=!busy && launching==0;
            gameMenu.Show(list,point);
        };
        list.KeyDown+=(s,e)=>{
            if(e.Control && (e.KeyCode==Keys.A || e.KeyCode==Keys.I)) {
                e.SuppressKeyPress=true;SelectGames(e.KeyCode==Keys.I);
            } else if(e.KeyCode==Keys.Delete) {
                e.SuppressKeyPress=true;DeleteGames();
            }
        };
    }
    void SelectGames(bool invert) {
        var previous=new HashSet<int>(list.SelectedIndices.Cast<int>());
        changingSelection=true;list.BeginUpdate();
        try {
            list.ClearSelected();
            for(int i=0;i<list.Items.Count;i++)if(!invert || !previous.Contains(i))list.SetSelected(i,true);
        } finally {list.EndUpdate();changingSelection=false;}
        list.Focus();list.Invalidate();ShowSelection();
    }

    void DeleteGames() {
        var selected=SelectedGames();
        if(busy || launching!=0 || selected.Length==0)return;
        try { DeleteSelection(selected,ConfirmDelete,RecycleGames); }
        catch(Exception ex) {Error("删除失败："+ex.Message);}
    }
    bool ConfirmDelete(Game[] selected) {
        using(var dialog=new Form {Text=selected.Length>1?"批量删除":"删除游戏",Font=Font,
            ClientSize=new Size(600,323),StartPosition=FormStartPosition.CenterParent,AutoScaleMode=AutoScaleMode.None,
            FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
            var warning=new Label {Text="将删除以下 "+selected.Length+" 个游戏的整个目录，包括目录内的存档。请先关闭游戏。\r\n优先移入回收站。若 Windows 提示永久删除，请谨慎确认。"};
            var names=new ListBox {HorizontalScrollbar=true,IntegralHeight=false};
            foreach(var g in selected)names.Items.Add(g.Title+"    "+g.Root);
            var cancel=new TileButton("取消","primary",null,()=>dialog.DialogResult=DialogResult.Cancel);
            var ok=new TileButton("确认删除","normal",null,()=>dialog.DialogResult=DialogResult.OK);
            warning.SetBounds(22,19,556,55);names.SetBounds(22,77,556,166);
            ok.SetBounds(336,261,116,40);cancel.SetBounds(464,261,114,40);
            dialog.Controls.AddRange(new Control[]{warning,names,ok,cancel});
            dialog.AcceptButton=dialog.CancelButton=cancel;
            dialog.Shown+=(s,e)=>{ink.Apply(dialog);cancel.Focus();};
            return dialog.ShowDialog(this)==DialogResult.OK;
        }
    }
    internal void DeleteSelection(Game[] selected,Func<Game[],bool> confirm,Action<string[]> recycle) {
        if(selected.Length==0 || busy || launching!=0 || !confirm(selected))return;
        if(busy || launching!=0)throw new IOException("正在处理游戏，请稍后再试。");
        var roots=new HashSet<string>(Paths);
        foreach(var game in selected) {
            var root=Path.GetFullPath(game.Root);
            if(!games.Any(g=>Paths.Equals(g.exe,game.exe)) || !InsideLibrary(root) || root.Length>=260 ||
               ContainsPath(root,RuntimeFolder) || ContainsPath(root,Base.TrimEnd('\\')) ||
               !Paths.Equals(LibraryEntry(root),game.exe) || !roots.Add(root))
                throw new IOException("无法确认游戏目录，请刷新后重试："+root);
        }
        if(roots.Any(a=>roots.Any(b=>!Paths.Equals(a,b) && ContainsPath(a,b))))
            throw new IOException("所选游戏目录存在嵌套，无法批量删除。");
        restoring=busy=true;
        try {
            ShowSelection();
            recycle(roots.ToArray());
        } finally {
            restoring=busy=false;
            foreach(var game in queue.Where(g=>roots.Contains(g.Root) && !Directory.Exists(g.Root)).ToArray()) {
                queue.Remove(game);jobs.Items.Remove(game);
            }
            RefreshLibrary();ShowSelection();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct ShellOperation {
        public IntPtr owner;
        public uint operation;
        public IntPtr from,to;
        public ushort flags;
        public int aborted;
        public IntPtr mappings,title;
    }
    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern int SHFileOperationW(ref ShellOperation operation);
    void RecycleGames(string[] roots) {
        // FO_DELETE, FOF_ALLOWUNDO | FOF_WANTNUKEWARNING. Keep all Shell prompts.
        var op=new ShellOperation {owner=Handle,operation=3,flags=0x4040,
            from=Marshal.StringToHGlobalUni(String.Join("\0",roots)+"\0\0")};
        try {
            int status=SHFileOperationW(ref op);
            int removed=roots.Count(root=>!Directory.Exists(root));
            Append("已删除 "+removed+" / "+roots.Length+" 个游戏。");
            if(op.aborted!=0)Append("Windows 已取消删除操作。");
            else if(status!=0 || removed!=roots.Length)throw new IOException("部分游戏未删除，Windows 返回 "+status+"。");
        } finally {Marshal.FreeHGlobal(op.from);}
    }
}
