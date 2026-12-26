using System;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;

class AnnouncementTests : HttpMessageHandler {
    string response;
    static void Check(bool value,string label) {if(!value)throw new Exception(label);}
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req,CancellationToken token) {
        Check(req.RequestUri.AbsoluteUri=="https://raw.githubusercontent.com/774417678/Diffcut-Tool/main/announcements.json","source");
        Check(req.Method==HttpMethod.Get && req.Content==null,"anonymous GET");
        return Task.FromResult(new HttpResponseMessage(response==null?HttpStatusCode.NotFound:HttpStatusCode.OK){Content=new StringContent(response??"")});
    }
    static int Main() {
        try {Run();return 0;}
        catch(Exception ex) {Console.Error.WriteLine(ex.GetType()+" "+ex.Message+" "+ex.StackTrace);return 1;}
    }
    static void Run() {
        const string feed=@"[
            {""title"":""All"",""body"":""Line\n2""},
            {""title"":""Older"",""body"":""old"",""beforeVersion"":""v2.7.8""},
            {""title"":""Range"",""body"":""mid"",""minVersion"":""2.7.8"",""beforeVersion"":""2.7.10""},
            {""title"":""New"",""body"":""new"",""minVersion"":""2.7.10""}
        ]";
        foreach(var pair in new[]{"2.7.7 Older","2.7.8 Range","2.7.9 Range","2.7.10 New","2.10.0 New"}) {
            var parts=pair.Split(' ');
            var items=new AnnouncementFeed(feed,new Version(parts[0])).Items;
            Check(items.Count==2 && items[0]=="【All】\r\nLine\r\n2" && items[1].StartsWith("【"+parts[1]+"】"),pair);
        }
        foreach(string invalid in new[]{@"{""beforVersion"":""1.0.0""}",@"{""minVersion"":null}",@"{""beforeVersion"":""2.7""}",
                @"{""beforeVersion"":""2.7.7"",""minVersion"":""2.7.7""}"}) {
            var json="[{\"title\":\"T\",\"body\":\"B\","+invalid.Substring(1)+"]";
            try {new AnnouncementFeed(json,UpdateCheck.Current);throw new Exception("accepted "+invalid);}
            catch(InvalidDataException) {}
        }
        Check(AnnouncementFeed.Fetch(CancellationToken.None,new AnnouncementTests()).GetAwaiter().GetResult()==null,"unpublished feed");
        var result=AnnouncementFeed.Fetch(CancellationToken.None,new AnnouncementTests{response=feed}).GetAwaiter().GetResult();
        var path=Path.Combine(Library.Base,"test-cache.json");
        try {
            result.Save(path);
            Check(AnnouncementFeed.Cached(path).Items[1]==result.Items[1],"cache round trip");
            new AnnouncementFeed("[]",UpdateCheck.Current).Save(path);
            Check(AnnouncementFeed.Cached(path).Items.Count==0,"withdrawn announcements");
            File.WriteAllText(path,"invalid");
            Check(AnnouncementFeed.Cached(path)==null,"invalid cache");
        } finally {File.Delete(path);}
        Console.WriteLine("Announcement range, transport and cache tests passed");
    }
}
