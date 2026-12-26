using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Threading.Tasks;
using System.Windows.Forms;

// Read only the mandatory label. The launcher and games always remain asInvoker.
internal static class DirectoryLabels {
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode,EntryPoint="GetNamedSecurityInfoW",ExactSpelling=true)]
    static extern uint SecurityInfo(string path,int type,uint info,IntPtr owner,IntPtr group,IntPtr dacl,out IntPtr sacl,out IntPtr descriptor);
    [DllImport("advapi32.dll")] static extern uint GetSecurityDescriptorLength(IntPtr descriptor);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
    internal static int Read(string path) {
        IntPtr sacl,sd;
        uint error=SecurityInfo(path,1,0x10,IntPtr.Zero,IntPtr.Zero,IntPtr.Zero,out sacl,out sd);
        if(error!=0)throw new Win32Exception((int)error);
        try {
            var bytes=new byte[GetSecurityDescriptorLength(sd)];Marshal.Copy(sd,bytes,0,bytes.Length);
            var acl=new RawSecurityDescriptor(bytes,0).SystemAcl;
            if(acl!=null)foreach(GenericAce ace in acl) {
                if((int)ace.AceType!=17 || (ace.AceFlags&AceFlags.InheritOnly)!=0)continue;
                byte[] data=new byte[ace.BinaryLength];ace.GetBinaryForm(data,0);
                string sid=new System.Security.Principal.SecurityIdentifier(data,8).Value;
                if(sid.StartsWith("S-1-16-",StringComparison.Ordinal))return int.Parse(sid.Substring(7));
            }
            return 8192; // unlabeled ordinary objects have effective medium integrity
        } finally {LocalFree(sd);}
    }
    static string Label(string path) {
        try {int n=Read(path);return n==4096?"低":n==8192?"中（普通）":n==12288?"高":"RID "+n;}
        catch(Exception){return "未能读取";}
    }
    static string CheckedPath(string target) {
        string path=Path.GetFullPath(target).TrimEnd('\\');
        if(path.Length<4 || path[1]!=':' || path.Contains("\"") || path.IndexOf(':',2)>=0 || path.Contains("*"))throw new IOException("只支持本机独立目录。");
        bool exe=String.Equals(path,Application.ExecutablePath,StringComparison.OrdinalIgnoreCase);
        if(!exe && !Directory.Exists(path))throw new IOException("找不到目录。");
        foreach(var root in new[]{Environment.GetFolderPath(Environment.SpecialFolder.Windows),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)}) {
            if(!String.IsNullOrEmpty(root) && (path+"\\").StartsWith(root+"\\",StringComparison.OrdinalIgnoreCase))throw new IOException("不调整系统和程序安装目录。");
        }
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw new IOException("不支持链接。");
        for(var d=new DirectoryInfo(Path.GetDirectoryName(path));d!=null;d=d.Parent)
            if((d.Attributes&FileAttributes.ReparsePoint)!=0)throw new IOException("不支持链接目录。");
        return path;
    }
    internal static void Show(Form owner) {
        var library=owner.Owner as Library;
        string game=library==null ? null : library.SelectedGameFolder;
        var exe=Application.ExecutablePath;
        using(var dialog=new Form {Text="Windows 完整性标签",ClientSize=new Size(620,302),Font=owner.Font,BackColor=owner.BackColor,ForeColor=owner.ForeColor,
            FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
            var colors=new Ink(owner.BackColor.GetBrightness()<.5f);
            var target=new ComboBox {DropDownStyle=ComboBoxStyle.DropDownList,FlatStyle=FlatStyle.Flat,BackColor=colors.Paper,ForeColor=colors.Text};
            target.SetBounds(24,22,572,32);dialog.Controls.Add(target);
            target.Items.Add("启动器程序（修复低完整性）");
            if(game!=null)target.Items.Add("当前选中的游戏目录（仅此目录）");
            var description=new Label {AutoEllipsis=true,UseMnemonic=false};description.SetBounds(24,68,572,148);dialog.Controls.Add(description);
            var medium=new Button {Text="设为中完整性",FlatStyle=FlatStyle.Flat};medium.SetBounds(24,238,160,40);dialog.Controls.Add(medium);
            var high=new Button {Text="申请高完整性",FlatStyle=FlatStyle.Flat};high.SetBounds(197,238,160,40);dialog.Controls.Add(high);
            var close=new Button {Text="关闭",FlatStyle=FlatStyle.Flat,DialogResult=DialogResult.Cancel};close.SetBounds(486,238,110,40);dialog.Controls.Add(close);dialog.CancelButton=close;
            Action refresh=delegate {
                bool folder=target.SelectedIndex==1;
                string path=folder?game:exe;
                high.Enabled=folder;
                description.Text="当前标签："+Label(path)+"\r\n"+path+"\r\n\r\n"+
                    (folder?"高完整性限制普通进程写入，可能导致存档、更新或启动失败。\r\n只修改所选文件夹本身，不递归。可在此改回中完整性。":"低完整性可能导致打开目录或 NW.js 启动失败。仅对可信启动器申请中完整性，完成后重新启动。不会以管理员身份运行游戏。")+"\r\n若系统拒绝请求，请重新解压到普通可写目录。";
            };
            target.SelectedIndexChanged+=(s,e)=>refresh();target.SelectedIndex=0;
            EventHandler apply=async (s,e)=>{
                bool raise=s==high;
                try {
                    string path=CheckedPath(target.SelectedIndex==1?game:exe);
                    int current=Read(path),next=raise?12288:8192;
                    if(current==next){MessageBox.Show(dialog,"当前已是目标完整性。");return;}
                    if(current>12288 || (!raise && target.SelectedIndex==0 && current>8192))throw new IOException("不修改受保护程序。");
                    if(raise && (target.SelectedIndex!=1 || !library.ValidSelectedFolder(path)))throw new IOException("请重新选择游戏目录。");
                    string warning=(raise?"高完整性会阻止普通程序写入，游戏可能无法保存！":"仅对来源可信的程序或目录继续。")+"\r\n\r\n确认将以下对象设为"+(raise?"高":"中")+"完整性？\r\n"+path;
                    if(MessageBox.Show(dialog,warning,dialog.Text,MessageBoxButtons.YesNo,MessageBoxIcon.Warning,MessageBoxDefaultButton.Button2)!=DialogResult.Yes)return;
                    target.Enabled=medium.Enabled=high.Enabled=close.Enabled=dialog.ControlBox=false;
                    var start=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"icacls.exe"),"\""+CheckedPath(path)+"\" /setintegritylevel "+(raise?"H":"M")) {
                        Verb="runas",UseShellExecute=true,WorkingDirectory=Environment.SystemDirectory
                    };
                    using(var p=Process.Start(start)) {
                        await Task.Run(()=>p.WaitForExit());
                        if(p.ExitCode!=0 || Read(path)!=next)throw new IOException("系统未应用目标标签。");
                    }
                    MessageBox.Show(dialog,"已核验新标签。请重新启动启动器或游戏。");
                }catch(Exception ex){MessageBox.Show(dialog,ex.Message+"\r\n可将可信便携包解压到普通可写位置。",dialog.Text);}
                finally{target.Enabled=medium.Enabled=close.Enabled=dialog.ControlBox=true;refresh();}
            };
            medium.Click+=apply;high.Click+=apply;dialog.ShowDialog(owner);
        }
    }
}
public partial class Library {
    internal string SelectedGameFolder { get { var game=list.SelectedItem as Game;return game==null || list.SelectedIndices.Count!=1?null:game.Root; } }
    internal bool ValidSelectedFolder(string path) {return Paths.Equals(path,SelectedGameFolder) && InsideLibrary(path);}
}
