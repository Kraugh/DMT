using System.Reflection;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace DMT.Inventory;

public sealed record UpdateOffer(string Version, string ReleaseUrl, string? DownloadUrl, string? Sha256);

public static class GitHubUpdates
{
    public static string CurrentVersion => typeof(GitHubUpdates).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion.Split('+')[0] ?? "0.0.0";
    public static async Task<UpdateOffer?> CheckAsync(string channel, CancellationToken cancellationToken = default)
    {
        if (channel is not ("stable" or "preview")) throw new ArgumentException("invalid_update_channel");
        using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(15) };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("DMT/" + CurrentVersion);
        client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        using var response = await client.GetAsync("https://api.github.com/repos/Kraugh/DMT/releases?per_page=30", cancellationToken);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(await response.Content.ReadAsStreamAsync(cancellationToken));
        return Select(document.RootElement, CurrentVersion, channel);
    }
    public static UpdateOffer? Select(JsonElement releases, string currentVersion, string channel)
    {
        UpdateOffer? best = null;
        foreach (var release in releases.EnumerateArray())
        {
            if (release.GetProperty("draft").GetBoolean()) continue;
            var tag = release.GetProperty("tag_name").GetString() ?? "";
            var version = tag.TrimStart('v');
            if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+(?:-[0-9A-Za-z.-]+)?$")) continue;
            if (!Version.TryParse(version.Split('-')[0], out _)) continue;
            if (channel != "preview" && (release.GetProperty("prerelease").GetBoolean() || version.Contains('-'))) continue;
            if (Compare(version, currentVersion) <= 0 || best != null && Compare(version, best.Version) <= 0) continue;
            string? download = null, hash = null;
            foreach (var asset in release.GetProperty("assets").EnumerateArray())
            {
                var url = asset.GetProperty("browser_download_url").GetString();
                if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme != "https" || uri.Host != "github.com" ||
                    !uri.AbsolutePath.StartsWith("/Kraugh/DMT/releases/download/" + Uri.EscapeDataString(tag) + "/", StringComparison.Ordinal) ||
                    !Path.GetFileName(uri.AbsolutePath).StartsWith("DMT-Setup-", StringComparison.Ordinal) || !uri.AbsolutePath.EndsWith("-win-x64.zip", StringComparison.Ordinal)) continue;
                if (asset.TryGetProperty("digest", out var digest) && Regex.IsMatch(digest.GetString() ?? "", @"^sha256:[0-9a-fA-F]{64}$"))
                { download = uri.AbsoluteUri; hash = digest.GetString()![7..]; break; }
            }
            best = new(version, "https://github.com/Kraugh/DMT/releases/tag/" + Uri.EscapeDataString(tag), download, hash);
        }
        return best;
    }
    public static int Compare(string left, string right)
    {
        var a = left.Split('+')[0].TrimStart('v').Split('-', 2); var b = right.Split('+')[0].TrimStart('v').Split('-', 2);
        var core = Version.Parse(a[0]).CompareTo(Version.Parse(b[0])); if (core != 0) return core;
        if (a.Length != b.Length) return a.Length == 1 ? 1 : -1;
        if (a.Length == 1) return 0;
        var x = a[1].Split('.'); var y = b[1].Split('.');
        for (var i = 0; i < Math.Min(x.Length, y.Length); i++)
        {
            var xn = int.TryParse(x[i], out var xv); var yn = int.TryParse(y[i], out var yv);
            var result = xn && yn ? xv.CompareTo(yv) : xn != yn ? xn ? -1 : 1 : string.CompareOrdinal(x[i], y[i]);
            if (result != 0) return result;
        }
        return x.Length.CompareTo(y.Length);
    }
}
