using System.IO;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;

namespace ModestyLauncher;

record ReleaseAsset(string Name, string Url);
record Release(string Tag, List<ReleaseAsset> Assets);

/// Minimal GitHub Releases client (no token needed for public repos).
static class GitHub
{
    static readonly HttpClient Http = CreateClient();

    static HttpClient CreateClient()
    {
        var c = new HttpClient { Timeout = TimeSpan.FromMinutes(5) };
        c.DefaultRequestHeaders.UserAgent.Add(new ProductInfoHeaderValue("ModestyLauncher", "1.0"));
        c.DefaultRequestHeaders.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        return c;
    }

    public static async Task<Release> LatestReleaseAsync(string repo)
    {
        try
        {
            var json = await Http.GetStringAsync($"https://api.github.com/repos/{repo}/releases/latest");
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            var assets = new List<ReleaseAsset>();
            foreach (var a in root.GetProperty("assets").EnumerateArray())
                assets.Add(new ReleaseAsset(a.GetProperty("name").GetString(),
                                            a.GetProperty("browser_download_url").GetString()));
            return new Release(root.GetProperty("tag_name").GetString(), assets);
        }
        catch
        {
            return null;
        }
    }

    public static async Task DownloadAsync(string url, string path)
    {
        using var resp = await Http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
        resp.EnsureSuccessStatusCode();
        await using var fs = File.Create(path);
        await resp.Content.CopyToAsync(fs);
    }

    /// "v1.2.3" -> 1.2.3
    public static Version ParseTag(string tag)
    {
        var t = (tag ?? "").Trim().TrimStart('v', 'V');
        return Version.TryParse(t, out var v) ? v : new Version(0, 0);
    }
}
