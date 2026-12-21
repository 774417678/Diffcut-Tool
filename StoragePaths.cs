using System;
using System.IO;
using System.Drawing;
using System.Windows.Forms;
using System.Web.Script.Serialization;

// Keep the paths file beside the launcher. Relative settings follow the portable folder.
public sealed class StoragePaths {
    public string game { get; set; }
    public StoragePaths() { game = "game"; }
    static readonly JavaScriptSerializer Json = new JavaScriptSerializer();
    static string Settings { get { return Path.Combine(Library.Base, "diffcut-paths.json"); } }
    public string Games { get { return Resolve(game); } }
    public string Runtimes { get { return Path.Combine(Library.Base, "runtime"); } }
    static string Resolve(string value) {
        if (String.IsNullOrWhiteSpace(value)) throw new IOException("路径不能为空。");
        value = value.Trim();
        if (Path.IsPathRooted(value) && !(value.Length >= 3 && value[1] == ':' && (value[2] == '\\' || value[2] == '/')))
            throw new IOException("请选择本地完整路径或相对于启动器的路径。");
        var full = Path.GetFullPath(Path.Combine(Library.Base, value));
        if (full.Length <= Path.GetPathRoot(full).Length) throw new IOException("请为库选择独立文件夹，不要使用磁盘根目录。");
        return full.TrimEnd('\\');
    }
    static bool Contains(string root, string path) {
        return (path.TrimEnd('\\') + "\\").StartsWith(root.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase);
    }
    static string Portable(string full) {
        return Contains(Library.Base, full) ? full.Substring(Library.Base.Length) : full;
    }
    public void Validate() {
        string a = Games, b = Runtimes;
        if (Contains(a,b) || Contains(b,a)) throw new IOException("游戏库和运行库不能相同或互相嵌套。");
        foreach (var path in new[] { a, b }) {
            if (Contains(path, Library.Base) || Contains(Path.Combine(Library.Base, "engine"), path) || Contains(Path.Combine(Library.Base, "rpg"), path))
                throw new IOException("请选择独立的库目录，不要包含启动器或使用程序组件目录。");
            for (var dir = new DirectoryInfo(path); dir != null; dir = dir.Parent)
                if (dir.Exists && (dir.Attributes & FileAttributes.ReparsePoint) != 0) throw new IOException("不支持链接目录：" + dir.FullName);
        }
        foreach (var path in new[] { a, b }) {
            Directory.CreateDirectory(path);
            using (new FileStream(Path.Combine(path, ".dt-write-" + Guid.NewGuid().ToString("N")), FileMode.CreateNew, FileAccess.Write, FileShare.None, 1, FileOptions.DeleteOnClose)) { }
        }
    }
    public static StoragePaths Load() {
        if (!File.Exists(Settings)) return new StoragePaths();
        var paths = Json.Deserialize<StoragePaths>(File.ReadAllText(Settings));
        if (paths == null) throw new IOException("存储设置无效。");
        return paths;
    }
    public void Save() {
        Validate();
        string temp = Settings + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try {
            File.WriteAllText(temp, Json.Serialize(new { game=Portable(Games) }));
            if (File.Exists(Settings)) File.Replace(temp, Settings, null);
            else File.Move(temp, Settings);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }
}

public sealed class StorageDialog : Form {
    readonly TextBox games = new TextBox();
    public StoragePaths Result { get; private set; }
    public StorageDialog(StoragePaths paths) {
        Text = "存储位置"; ClientSize = new Size(680, 307);
        FormBorderStyle = FormBorderStyle.FixedDialog; StartPosition = FormStartPosition.CenterParent;
        MinimizeBox = MaximizeBox = false; AutoScaleMode = AutoScaleMode.None;
        Font = new Font("Microsoft YaHei UI", 10); BackColor = Color.FromArgb(16,21,31); ForeColor = Color.WhiteSmoke;
        Row("游戏库", games, paths.Games, 17);
        var fixedPath = new TextBox { ReadOnly = true, Text = paths.Runtimes };
        var title = new Label { Text = "公共运行库（固定在工具目录内）" };
        title.SetBounds(22, 93, 600, 24); Controls.Add(title);
        fixedPath.SetBounds(22, 121, 636, 29); Controls.Add(fixedPath);
        var note = new Label { Text = "游戏库可放在其他磁盘，切换不会搬动或删除旧文件。相对路径以工具目录为准。\r\n迁移启动器时，请一并带上 runtime 文件夹。", ForeColor = Color.LightSteelBlue };
        note.SetBounds(22, 172, 640, 59); Controls.Add(note);
        AddButton("恢复默认", 22, 248, delegate { games.Text = "game"; });
        CancelButton = AddButton("取消", 429, 248, delegate { DialogResult = DialogResult.Cancel; });
        AcceptButton = AddButton("保存并切换", 550, 248, delegate {
            try {
                var next = new StoragePaths { game = games.Text };
                next.Save(); Result = next; DialogResult = DialogResult.OK;
            } catch (Exception ex) { MessageBox.Show(this, ex.Message, Text, MessageBoxButtons.OK, MessageBoxIcon.Warning); }
        });
    }
    Button AddButton(string name, int x, int y, EventHandler action) {
        var b = new Button { Text = name, FlatStyle = FlatStyle.Flat, BackColor = Color.FromArgb(42,53,73) };
        b.SetBounds(x, y, 108, 34); b.Click += action; Controls.Add(b); return b;
    }
    void Row(string label, TextBox field, string value, int y) {
        var title = new Label { Text = label }; title.SetBounds(22, y, 500, 24); Controls.Add(title);
        field.Text = value; field.SetBounds(22,y+28,514,29); Controls.Add(field);
        AddButton("浏览…", 550, y+24, delegate {
            using (var picker = new FolderBrowserDialog { Description="选择" + label, ShowNewFolderButton=true }) {
                if (Path.IsPathRooted(field.Text) && Directory.Exists(field.Text)) picker.SelectedPath = field.Text;
                if (picker.ShowDialog(this) == DialogResult.OK) field.Text = picker.SelectedPath;
            }
        });
    }
}
