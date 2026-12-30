using System;
using System.Collections.Generic;
using System.Net.Http;
using System.Security.Authentication;
using System.Threading;
using System.Threading.Tasks;
using System.Web.Script.Serialization;

internal static class UpdateCheck {
    internal const string Repo = "774417678/Diffcut-Tool";
    const string Endpoint = "https://api.github.com/repos/" + Repo + "/releases/latest";
    internal const string ReleasePage = "https://github.com/" + Repo + "/releases/latest";
    // The assembly's fourth component is a build revision, not part of a release tag.
    internal const string Display = "3.0.1demo";
    internal static readonly Version Current = new Version(typeof(UpdateCheck).Assembly.GetName().Version.ToString(3));

    internal static Version ParseStable(string json) {
        var data = new JavaScriptSerializer { RecursionLimit = 24 }.DeserializeObject(json) as Dictionary<string, object>;
        object tag, draft, preview;
        if (data == null || !data.TryGetValue("draft", out draft) || !false.Equals(draft)
            || !data.TryGetValue("prerelease", out preview) || !false.Equals(preview)
            || !data.TryGetValue("tag_name", out tag) || !(tag is string)) return null;
        return ParseTag((string)tag);
    }

    internal static Version ParseTag(string value) {
        if (value.StartsWith("v", StringComparison.OrdinalIgnoreCase)) value = value.Substring(1);
        Version version;
        return Version.TryParse(value, out version) && version.Build >= 0 && version.Revision < 0
            && value == version.ToString() ? version : null;
    }

    internal static HttpClient Client(HttpMessageHandler handler) {
        var http = new HttpClient(handler ?? new HttpClientHandler {
            AllowAutoRedirect = false, UseCookies = false, SslProtocols = SslProtocols.Tls12
        });
        http.Timeout = TimeSpan.FromSeconds(6);
        http.MaxResponseContentBufferSize = 256 * 1024;
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Diffcut-Tool/" + Current);
        return http;
    }

    // Run even proxy discovery off the UI thread. No Git installation or account needed.
    internal static async Task<Version> CheckAsync(CancellationToken token, HttpMessageHandler handler = null) {
        Version latest = await LatestAsync(token, handler).ConfigureAwait(false);
        return latest != null && latest > Current ? latest : null;
    }

    // A successful check may return the current (or an older) release. Only errors return null.
    internal static async Task<Version> LatestAsync(CancellationToken token, HttpMessageHandler handler = null) {
        try {
            using (var http = Client(handler)) {
                http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                using (var response = await http.GetAsync(Endpoint, token).ConfigureAwait(false)) {
                    if ((int)response.StatusCode == 403 || (int)response.StatusCode == 429) {
                        // GitHub's public latest-release redirect has a separate rate limit.
                        using (var page = await http.GetAsync(ReleasePage, HttpCompletionOption.ResponseHeadersRead, token).ConfigureAwait(false)) {
                            var location = page.Headers.Location;
                            const string prefix = "https://github.com/" + Repo + "/releases/tag/";
                            if ((int)page.StatusCode != 302 || location == null || !location.IsAbsoluteUri
                                || !location.AbsoluteUri.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return null;
                            return ParseTag(location.AbsoluteUri.Substring(prefix.Length));
                        }
                    }
                    if (!response.IsSuccessStatusCode) return null;
                    return ParseStable(await response.Content.ReadAsStringAsync().ConfigureAwait(false));
                }
            }
        } catch (Exception) {
            // Offline, cancelled, rate-limited or malformed response: never interrupt startup.
            return null;
        }
    }
}
