using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;
using System.Windows.Forms;

internal sealed class AnnouncementFeed {
    const string Url="https://raw.githubusercontent.com/"+UpdateCheck.Repo+"/main/announcements.json";
    internal readonly List<string> Items=new List<string>();
    internal readonly string Json;

    static Version Bound(Dictionary<string,object> item,string key) {
        object field;
        if(!item.TryGetValue(key,out field))return null;
        var bound=field is string?UpdateCheck.ParseTag((string)field):null;
        if(bound==null)throw new InvalidDataException("公告版本格式无效");
        return bound;
    }
    static string Required(Dictionary<string,object> item,string key) {
        object field;
        if(!item.TryGetValue(key,out field) || String.IsNullOrWhiteSpace(field as string) || ((string)field).Contains('\0'))
            throw new InvalidDataException("公告缺少标题或正文");
        return ((string)field).Trim().Replace("\r\n","\n").Replace('\r','\n').Replace("\n","\r\n");
    }
    internal AnnouncementFeed(string json,Version current) {
        Json=json;
        var rows=new JavaScriptSerializer {RecursionLimit=8,MaxJsonLength=256*1024}.DeserializeObject(json) as object[];
        if(rows==null)throw new InvalidDataException("公告列表格式无效");
        foreach(var row in rows) {
            var item=row as Dictionary<string,object>;
            // Reject misspelled version keys so they never become broadcasts.
            if(item==null || item.Keys.Any(k=>k!="title" && k!="body" && k!="minVersion" && k!="beforeVersion" && k!="platform"))
                throw new InvalidDataException("公告字段无效");
            if(item.ContainsKey("platform") && !new[]{"windows","all"}.Contains(Required(item,"platform"),StringComparer.OrdinalIgnoreCase))continue;
            var min=Bound(item,"minVersion");
            var before=Bound(item,"beforeVersion");
            if(min!=null && before!=null && min>=before)throw new InvalidDataException("公告版本区间无效");
            string title=Required(item,"title"),body=Required(item,"body");
            if((min==null || current>=min) && (before==null || current<before))
                Items.Add("【"+title+"】\r\n"+body);
        }
    }
    internal static async Task<AnnouncementFeed> Fetch(CancellationToken token,HttpMessageHandler handler=null) {
        using(var http=UpdateCheck.Client(handler)){
            http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github.raw+json");
            try{return await Download(http,Url,token).ConfigureAwait(false);}
            catch(Exception){
                if(handler!=null || token.IsCancellationRequested)throw;
            }
            return await Download(http,"https://api.github.com/repos/"+UpdateCheck.Repo+"/contents/announcements.json?ref=main",token).ConfigureAwait(false);
        }
    }
    static async Task<AnnouncementFeed> Download(HttpClient http,string url,CancellationToken token){
        using(var response=await http.GetAsync(url,token).ConfigureAwait(false)){
            if(response.StatusCode==System.Net.HttpStatusCode.NotFound)return null;
            response.EnsureSuccessStatusCode();
            return new AnnouncementFeed(await response.Content.ReadAsStringAsync().ConfigureAwait(false),UpdateCheck.Current);
        }
    }
    // Re-evaluate cached rules after every launcher upgrade.
    internal static AnnouncementFeed Cached(string path) {
        try {
            var file=new FileInfo(path);
            if(file.Exists && file.Length<=256*1024 && (file.Attributes&FileAttributes.ReparsePoint)==0)
                return new AnnouncementFeed(File.ReadAllText(path),UpdateCheck.Current);
        } catch(Exception) {}
        return null;
    }
    internal void Save(string path) {
        string temp=path+"."+Guid.NewGuid().ToString("N")+".tmp";
        try {
            File.WriteAllText(temp,Json);
            if(File.Exists(path))File.Replace(temp,path,null);
            else File.Move(temp,path);
        } finally {if(File.Exists(temp))File.Delete(temp);}
    }
}

public partial class Library {
    static string AnnouncementPath {get{return Path.Combine(Base,"diffcut-announcements.json");}}
    TileButton announcements,refreshNews;
    TextBox newsText;
    Label newsStatus;
    AnnouncementFeed feed;
    bool fetching;
    string newsState="";

    void DisplayNews() {
        int count=feed==null?0:feed.Items.Count;
        announcements.Text=count==0?"公告":"公告 "+(count>99?"99+":count.ToString());
        announcements.StyleKey=count>0?"active":"quiet";
        announcements.Invalidate();
        if(newsText==null || newsText.IsDisposed)return;
        newsStatus.Text="本机 v"+UpdateCheck.Display+"  ·  "+(fetching?"正在获取 GitHub 公告…":newsState);
        refreshNews.Enabled=!fetching;
        newsText.Text=feed==null?(fetching?"正在加载…":"暂无可用公告，请稍后刷新。"):
            count==0?"当前版本暂无公告。":String.Join("\r\n\r\n",feed.Items);
    }
    async void RefreshAnnouncements() {
        if(fetching)return;
        fetching=true;
        var token=update.Token;
        DisplayNews();
        try {
            var fresh=await Task.Run(()=>AnnouncementFeed.Fetch(token));
            if(token.IsCancellationRequested || IsDisposed)return;
            if(fresh==null) {
                newsState=feed==null?"仓库尚未发布公告":"仓库未提供公告，显示上次获取的内容";
                return;
            }
            feed=fresh;
            newsState="已从 GitHub 更新";
            try {fresh.Save(AnnouncementPath);}
            catch(IOException) {newsState+="，无法保存缓存";}
            catch(UnauthorizedAccessException) {newsState+="，无法保存缓存";}
        } catch(Exception) {
            newsState=feed==null?"未能获取 GitHub 公告":"刷新失败，显示上次获取的公告";
        } finally {
            fetching=false;
            if(!token.IsCancellationRequested && !IsDisposed)DisplayNews();
        }
    }
    void OpenAnnouncements() {
        using(var dialog=new Form {Text="公告栏",ClientSize=new Size(540,372),Font=Font,AutoScaleMode=AutoScaleMode.None,
                StartPosition=FormStartPosition.CenterParent,FormBorderStyle=FormBorderStyle.FixedDialog,MinimizeBox=false,MaximizeBox=false,ShowInTaskbar=false}) {
            var title=new Label {Text="公告栏",Font=heading,Bounds=new Rectangle(18,14,90,31)};
            newsStatus=new Label {Tag="dim",Bounds=new Rectangle(110,14,410,30),TextAlign=ContentAlignment.MiddleRight};
            dialog.Paint+=(s,e)=>{
                e.Graphics.SmoothingMode=System.Drawing.Drawing2D.SmoothingMode.AntiAlias;
                Ink.Fill(e.Graphics,ink.Paper,new Rectangle(20,55,500,245),12,ink.Line);
            };
            newsText=new TextBox {ReadOnly=true,Multiline=true,ScrollBars=ScrollBars.Vertical,BorderStyle=BorderStyle.None,
                Bounds=new Rectangle(36,69,468,216),TabStop=false};
            refreshNews=new TileButton("刷新","normal",null,RefreshAnnouncements){Bounds=new Rectangle(310,316,100,38)};
            var close=new TileButton("关闭","primary",null,dialog.Close){Bounds=new Rectangle(420,316,100,38)};
            dialog.Controls.AddRange(new Control[]{title,newsStatus,newsText,refreshNews,close});
            dialog.CancelButton=close;
            dialog.Shown+=(s,e)=>{ink.Apply(dialog);close.Focus();};
            ink.Apply(dialog);
            DisplayNews();
            if(feed==null && !fetching)RefreshAnnouncements();
            try {dialog.ShowDialog(this);}
            finally {newsText=null;newsStatus=null;refreshNews=null;}
        }
    }
}
