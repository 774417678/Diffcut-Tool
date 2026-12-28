using System;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Forms;

public partial class Library {
    // Locate main.js only for games that actually boot a DCP-protected package.
    internal static string DcpMainPath(Game game) {
        if(game==null || String.IsNullOrEmpty(game.Root))return null;
        if(!File.Exists(Path.Combine(game.Root,"game.dcp")))return null;
        foreach(var relative in new[]{"package.nw/js/main.js","www/js/main.js","js/main.js"}) {
            var main=Path.Combine(game.Root,relative);
            if(!File.Exists(main))continue;
            var js=Path.GetDirectoryName(main);
            if(!File.Exists(Path.Combine(js,"DCP_AssetProtection.bin")))continue;
            try {
                var text=File.ReadAllText(main);
                if(text.Contains("evalNWBin"))return main;
            } catch(IOException) { } catch(UnauthorizedAccessException) { }
        }
        return null;
    }

    async void ExtractDcpKey() {
        var game=list.SelectedItem as Game;
        if(game==null || busy || launching!=0)return;
        var main=DcpMainPath(game);
        if(main==null) {
            Error("所选游戏不包含可识别的 DCP 资源包。");
            return;
        }
        if(MessageBox.Show(this,
            "将临时启动一次游戏，从游戏自带的 NW.js 运行时中提取 DCP 解密密钥。\r\n"+
            "游戏窗口可能短暂出现，完成后会自动关闭。\r\n\r\n是否继续？",
            "提取 DCP 密钥",MessageBoxButtons.OKCancel,MessageBoxIcon.Question)!=DialogResult.OK)return;
        launching++;
        ShowSelection();
        var temp=Path.Combine(Path.GetTempPath(),"diffcut-dcp-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(temp);
        var keyFile=Path.Combine(temp,"dcp-key.txt");
        byte[] original=null;
        Process process=null;
        try {
            original=File.ReadAllBytes(main);
            var text=File.ReadAllText(main,Encoding.UTF8);
            var marker="if (++this.loadCount === this.numScripts)";
            var at=text.IndexOf(marker,StringComparison.Ordinal);
            if(at<0)throw new IOException("无法识别 main.js 的启动入口，当前游戏结构暂不支持自动提取。");
            var brace=text.IndexOf('{',at);
            if(brace<0)throw new IOException("无法识别 main.js 的启动入口。");
            var insertion=brace+1;
            var b64=Convert.ToBase64String(original);
            var hook=
                "\n            try{require(\"fs\").writeFileSync("+JsString(main)+",Buffer.from(\""+b64+"\",\"base64\"));}catch(e){}\n"+
                "            (function(){try{const fs=require(\"fs\");const crypto=require(\"crypto\");"+
                "const orig=crypto.createDecipheriv;crypto.createDecipheriv=function(a,k,i){"+
                "const d=orig.apply(this,arguments);try{if(a===\"aes-256-gcm\" && k && k.length===32)"+
                "fs.writeFileSync("+JsString(keyFile)+",Buffer.from(k).toString(\"hex\"));}catch(e){}"+
                "return d;};}catch(e){}})();\n";
            File.WriteAllText(main,text.Substring(0,insertion)+hook+text.Substring(insertion),new UTF8Encoding(false));
            Append("正在提取 DCP 密钥  "+game.name);
            process=game.Launch(game.Shared?game.RuntimeKey():null);
            var deadline=DateTime.UtcNow.AddSeconds(35);
            while(DateTime.UtcNow<deadline) {
                if(File.Exists(keyFile))break;
                if(process.HasExited)break;
                await Task.Delay(100);
            }
            if(!File.Exists(keyFile)) {
                var exited=process.HasExited?"（游戏进程已退出）":"（等待超时）";
                throw new IOException("未提取到 DCP 密钥。请确认游戏能正常启动，且使用原版 NW.js 运行时。"+exited);
            }
            var key=File.ReadAllText(keyFile).Trim();
            if(!System.Text.RegularExpressions.Regex.IsMatch(key,@"\A[0-9a-fA-F]{64}\z"))
                throw new IOException("提取到的密钥格式无效。");
            var target=Path.Combine(game.Root,"dcp-key.txt");
            File.WriteAllText(target,key+"\r\n",new UTF8Encoding(false));
            Append("已提取 DCP 密钥："+target);
            MessageBox.Show(this,
                "DCP 密钥提取成功。\r\n\r\n已生成：\r\n"+target+
                "\r\n\r\n请将该 dcp-key.txt 复制到安卓端对应游戏的目录中（与 game.dcp 同级），然后重新启动游戏。",
                "提取 DCP 密钥",MessageBoxButtons.OK,MessageBoxIcon.Information);
        } catch(Exception ex) {
            if(!IsDisposed)Error(ex.Message);
        } finally {
            try {
                if(process!=null && !process.HasExited)KillTree(process);
            } catch(Exception ignored) { }
            try {
                if(original!=null)File.WriteAllBytes(main,original);
            } catch(Exception ignored) { }
            try { Directory.Delete(temp,true); } catch(Exception ignored) { }
            launching--;
            if(!IsDisposed)ShowSelection();
        }
    }

    static void KillTree(Process process) {
        try {
            var info=new ProcessStartInfo("taskkill","/PID "+process.Id+" /T /F") {
                UseShellExecute=false,CreateNoWindow=true
            };
            using(var killer=Process.Start(info))killer?.WaitForExit(4000);
        } catch(Exception ignored) { }
        try { if(!process.HasExited)process.Kill(); } catch(Exception ignored) { }
    }

    static string JsString(string value) {
        var result=new StringBuilder("\"");
        foreach(var c in value) {
            switch(c) {
                case '\\':result.Append("\\\\");break;
                case '"':result.Append("\\\"");break;
                case '\r':result.Append("\\r");break;
                case '\n':result.Append("\\n");break;
                case '\u2028':result.Append("\\u2028");break;
                case '\u2029':result.Append("\\u2029");break;
                default:result.Append(c);break;
            }
        }
        return result.Append('"').ToString();
    }
}
