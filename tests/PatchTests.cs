using System;
using System.Net;
using System.Net.Http;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
class PatchTests : HttpMessageHandler {
    string payload = "abc";
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        if (request.RequestUri.Host == "github.com") {
            var redir = new HttpResponseMessage(HttpStatusCode.Redirect);
            redir.Headers.Location=new Uri("https://release-assets.githubusercontent.com/test");
            return Task.FromResult(redir);
        }
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) {Content=new StringContent(payload)});
    }
    static void Main(){
        string name="Diffcut-v2.3.0-to-v2.3.1.zip";
        string json="{\"tag_name\":\"v2.3.1\",\"draft\":false,\"prerelease\":false,\"assets\":[{\"name\":\""+name+"\",\"size\":3,\"digest\":\"sha256:ba7816bf8f01cfea414140de5dae2223b00361a396177a9cb410ff61f20015ad\",\"browser_download_url\":\"https://github.com/774417678/Diffcut-Tool/releases/download/v2.3.1/"+name+"\"}]}";
        var v=new Version(2,3,1);
        if(UpdateCheck.Current!=new Version(2,3,0)) {
            v=new Version(UpdateCheck.Current.Major, UpdateCheck.Current.Minor,UpdateCheck.Current.Build+1);
            json=json.Replace("2.3.1",v.ToString()).Replace("2.3.0",UpdateCheck.Current.ToString());
        }
        var patch=Patch.Parse(json,v);
        if(patch==null || Patch.Parse(json.Replace("sha256:",""),v)!=null || Patch.Parse(json.Replace("github.com","example.org"),v)!=null || Patch.Parse(json.Replace(UpdateCheck.Current.ToString(),"0.0.0"),v)!=null)throw new Exception("Asset matching");
        string fullName="Diffcut-Tool-v"+v+"-Windows-x64.zip";
        string fullAsset=json.Substring(json.IndexOf("[{",StringComparison.Ordinal)+1).TrimEnd('}',']')+"}";
        fullAsset=fullAsset.Replace("Diffcut-v"+UpdateCheck.Current+"-to-v"+v+".zip",fullName);
        string both=json.Replace("]}",","+fullAsset+"]}");
        if(Patch.Parse(both,v).Full || !Patch.Parse(both,v,false).Full || Patch.Parse(json,v,false)!=null)
            throw new Exception("Full release recovery selection");
        var handler=new PatchTests();
        using(var client=new HttpClient(handler)) {
            if(patch.Download(client,CancellationToken.None).GetAwaiter().GetResult().Length!=3)throw new Exception();
            handler.payload="abd";
            try{patch.Download(client,CancellationToken.None).GetAwaiter().GetResult();throw new Exception("digest");} catch(InvalidDataException){}
        }
    }
}
