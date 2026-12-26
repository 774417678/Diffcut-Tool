using System;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using System.Reflection;
[assembly: AssemblyVersion("2.1.0.0")]

class UpdateTests : HttpMessageHandler {
    string body;
    HttpStatusCode status;
    bool requested;
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token) {
        if (requested && request.RequestUri.AbsoluteUri == UpdateCheck.ReleasePage) {
            var redirect = new HttpResponseMessage(HttpStatusCode.Found);
            if (body.StartsWith("https://")) redirect.Headers.Location = new Uri(body);
            return Task.FromResult(redirect);
        }
        requested = request.Method == HttpMethod.Get && request.Content == null &&
            request.RequestUri.AbsoluteUri == "https://api.github.com/repos/774417678/Diffcut-Tool/releases/latest" &&
            request.Headers.UserAgent.ToString() == "Diffcut-Tool/2.1.0";
        if (body == null) throw new HttpRequestException("offline");
        if (body == "cancel") throw new OperationCanceledException();
        return Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body) });
    }
    static void Expect(string body, string expected = null, HttpStatusCode status = HttpStatusCode.OK) {
        var mock = new UpdateTests { body = body, status = status };
        var version = UpdateCheck.CheckAsync(CancellationToken.None, mock).GetAwaiter().GetResult();
        if (!mock.requested || (version == null ? null : version.ToString()) != expected)
            throw new Exception("Unexpected release check result: " + version);
    }
    static string Stable(string tag) {
        return "{\"tag_name\":\"" + tag + "\",\"draft\":false,\"prerelease\":false}";
    }
    static void Main() {
        foreach(var tag in new[]{"v2.1.0","v2.0.0","v2.10.0", "bad"}) {
            var result=UpdateCheck.LatestAsync(CancellationToken.None,new UpdateTests{body=Stable(tag),status=HttpStatusCode.OK}).GetAwaiter().GetResult();
            if((result==null?"bad":"v"+result)!=tag)throw new Exception("manual version or error state");
        }
        Expect(Stable("v2.2.0"), "2.2.0"); // Upgrade path from the previous public launcher.
        Expect(Stable("v2.10.0"), "2.10.0");
        Expect(Stable("2.1.1"), "2.1.1");
        foreach (var tag in new[] {"v2.1.0", "v2.0.99", "v3.0.0-rc1", "v3.1", "v3.0.0.1", "v3.0.0/other"}) Expect(Stable(tag));
        Expect(Stable("v3.0.0").Replace("draft\":false", "draft\":true"));
        Expect(Stable("v3.0.0").Replace("prerelease\":false", "prerelease\":true"));
        Expect(Stable("v3.0.0"), null, HttpStatusCode.Forbidden);
        Expect("https://github.com/774417678/Diffcut-Tool/releases/tag/v2.7.3", "2.7.3", HttpStatusCode.Forbidden);
        Expect("https://github.com/other/project/releases/tag/v9.0.0", null, (HttpStatusCode)429);
        Expect(null); Expect("cancel"); Expect("<html>"); Expect("{}"); Expect(new string('x', 300000));
    }
}
