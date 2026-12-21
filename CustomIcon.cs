using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using System.Windows.Forms;

internal static partial class GameArt {
    // Key by library-relative directory, not EXE: switching NW.js runtimes changes the entry.
    internal static string CustomName(Game game) {
        return Path.Combine(".dt-icons",LibraryKey(Library.GameFolder,game)+".png");
    }
    internal static string LibraryKey(string root,Game game) {
        string prefix=root.TrimEnd('\\')+"\\";
        if(!game.Root.StartsWith(prefix,StringComparison.OrdinalIgnoreCase))throw new IOException("游戏不在当前游戏库中。");
        var key=game.Root.Substring(prefix.Length).ToUpperInvariant();
        using(var sha=SHA256.Create()) {
            string id=BitConverter.ToString(sha.ComputeHash(Encoding.UTF8.GetBytes(key))).Replace("-","");
            return id;
        }
    }
    internal static Bitmap Thumbnail(string file) {
        var info=new FileInfo(file);
        if(!info.Exists || (info.Attributes&FileAttributes.ReparsePoint)!=0 || info.Length>16*1024*1024)
            throw new IOException("请选择不超过 16 MiB 的本地图片。");
        string type=info.Extension.ToLowerInvariant();
        using(var stream=File.OpenRead(file)) {
            if(type==".ico") {
                using(var icon=new Icon(stream,new Size(128,128)))return icon.ToBitmap();
            }
            if(type!=".png" && type!=".jpg" && type!=".jpeg" && type!=".bmp")throw new IOException("不支持的图片格式。");
            using(var image=Image.FromStream(stream,false,false)) {
                if(image.RawFormat.Guid!=ImageFormat.Png.Guid && image.RawFormat.Guid!=ImageFormat.Jpeg.Guid && image.RawFormat.Guid!=ImageFormat.Bmp.Guid)
                    throw new IOException("图片内容与支持的格式不符。");
                if(image.Width>8192 || image.Height>8192 || (long)image.Width*image.Height>32000000)
                    throw new IOException("图片过大，请先缩小到 3200 万像素以内，单边不超过 8192 像素。");
                var result=new Bitmap(128,128,PixelFormat.Format32bppArgb);
                try {
                    using(var g=Graphics.FromImage(result))using(var attrs=new ImageAttributes()) {
                        attrs.SetWrapMode(WrapMode.TileFlipXY);
                        g.InterpolationMode=InterpolationMode.HighQualityBicubic;
                        g.PixelOffsetMode=PixelOffsetMode.HighQuality;
                        int size=Math.Max(image.Width,image.Height);
                        int w=Math.Max(1,image.Width*128/size),h=Math.Max(1,image.Height*128/size);
                        g.DrawImage(image,new Rectangle((128-w)/2,(128-h)/2,w,h),0,0,image.Width,image.Height,GraphicsUnit.Pixel,attrs);
                    }
                    return result;
                } catch {result.Dispose();throw;}
            }
        }
    }
    internal static void Store(Game game,Bitmap icon) {
        var path=Path.Combine(Library.GameFolder,CustomName(game));
        var dir=Path.GetDirectoryName(path);
        if(icon!=null)Directory.CreateDirectory(dir);
        if(!Directory.Exists(dir))return;
        if((File.GetAttributes(dir)&FileAttributes.ReparsePoint)!=0 ||
           (File.Exists(path) && (File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0))throw new IOException("图标目录或文件不能是链接。");
        if(icon==null){File.Delete(path);return;}
        var temp=Path.Combine(dir,Guid.NewGuid().ToString("N")+".tmp");
        try {
            using(var stream=new FileStream(temp,FileMode.CreateNew,FileAccess.Write,FileShare.None))icon.Save(stream,ImageFormat.Png);
            if(File.Exists(path))File.Replace(temp,path,null);else File.Move(temp,path);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

public partial class Library {
    TileButton editArt;
    internal void ChangeIcon(Game game,Bitmap image) {
        if(!ValidSelectedFolder(game.Root) || !File.Exists(game.exe) || Linked(game.exe))throw new IOException("游戏目录已变化，请重新选择。");
        GameArt.Store(game,image);
        loading.Remove(game.exe);
        Bitmap old;
        if(avatars.TryGetValue(game.exe,out old) && old!=null)old.Dispose();
        avatars.Remove(game.exe);
        list.Invalidate();Invalidate(new Rectangle(356,78,700,208));
        Append(game.name+(image==null?"  已恢复自动图标":"  已更新游戏图标"));
    }
    void EditIcon() {
        var game=list.SelectedItem as Game;
        if(game==null)return;
        using(var dialog=new Form {Text="更换图标 · "+game.name,ClientSize=new Size(454,211),Font=Font,
            AutoScaleMode=AutoScaleMode.None,FormBorderStyle=FormBorderStyle.FixedDialog,StartPosition=FormStartPosition.CenterParent,
            MaximizeBox=false,MinimizeBox=false,ShowInTaskbar=false})
        using(var preview=new PictureBox {SizeMode=PictureBoxSizeMode.Zoom,BackColor=ink.Paper}) {
            bool reset=false;
            var tipText=new Label {Text="PNG / JPG / BMP / ICO，最大 16 MiB\r\n仅在游戏库中显示，不修改游戏程序。"};
            var save=new TileButton("保存图标","primary",null,()=>dialog.DialogResult=DialogResult.OK){Enabled=false};
            var choose=new TileButton("选择图片…","active",null,delegate {
                using(var pick=new OpenFileDialog {Title="选择游戏图标",Filter="图片或图标|*.png;*.jpg;*.jpeg;*.bmp;*.ico",RestoreDirectory=true}) {
                    if(pick.ShowDialog(dialog)!=DialogResult.OK)return;
                    try {
                        Bitmap next=GameArt.Thumbnail(pick.FileName);
                        if(preview.Image!=null)preview.Image.Dispose();preview.Image=next;
                        reset=false;save.Enabled=true;
                    } catch(Exception ex) {MessageBox.Show(dialog,"无法使用这张图片。\r\n"+ex.Message,dialog.Text,MessageBoxButtons.OK,MessageBoxIcon.Warning);}
                }
            });
            var automatic=new TileButton("恢复默认","normal",null,delegate {
                if(preview.Image!=null)preview.Image.Dispose();preview.Image=GameArt.Automatic(game);
                reset=true;save.Enabled=true;
            });
            var cancel=new TileButton("取消","quiet",null,()=>dialog.DialogResult=DialogResult.Cancel);
            preview.SetBounds(22,23,106,106);tipText.SetBounds(147,26,300,55);
            choose.SetBounds(147,87,121,39);automatic.SetBounds(277,87,118,39);
            cancel.SetBounds(218,151,91,40);save.SetBounds(317,151,115,40);
            dialog.Controls.AddRange(new Control[]{preview,tipText,choose,automatic,cancel,save});
            dialog.AcceptButton=save;dialog.CancelButton=cancel;
            dialog.HandleCreated+=(s,e)=>ink.Apply(dialog);
            preview.Image=GameArt.Read(game);
            try {
                if(dialog.ShowDialog(this)==DialogResult.OK)ChangeIcon(game,reset?null:(Bitmap)preview.Image);
            } finally {if(preview.Image!=null)preview.Image.Dispose();}
        }
    }
}
