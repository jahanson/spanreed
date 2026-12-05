using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Spanreed.Core.Updates;

/// <summary>The app and the addon are released separately, each with its own version and tag.</summary>
public enum ReleaseProduct
{
    App,
    Addon,
}

public sealed record ReleaseAsset(string Name, Uri Url, long Size, string? Sha256);

public sealed record ReleaseInfo(string Tag, ReleaseProduct Product, SemVersion Version, Uri Page, IReadOnlyList<ReleaseAsset> Assets)
{
    /// <summary>The file this release ships for its product: the win-x64 app zip or the addon zip.</summary>
    public ReleaseAsset? Payload => Assets.FirstOrDefault(a => string.Equals(a.Name, PayloadName(Product, Version), StringComparison.Ordinal));

    public static string PayloadName(ReleaseProduct product, SemVersion version) => product == ReleaseProduct.App
        ? $"spanreed-{version}-win-x64.zip"
        : $"spanreed-addon-{version}.zip";
}

/// <summary>
/// Reads Spanreed's GitHub releases, anonymously. App releases are tagged app-v&lt;version&gt; and addon
/// releases addon-v&lt;version&gt;. Releases from before the split (v0.1.x) carried both, so a v&lt;version&gt; tag
/// counts for whichever product it has a payload for.
/// </summary>
public sealed class ReleaseFeed(HttpClient http, string repository = ReleaseFeed.DefaultRepository)
{
    public const string DefaultRepository = "jahanson/spanreed";
    private const long MaxDownloadBytes = 512L * 1024 * 1024;

    public string Repository { get; } = repository;

    public async Task<IReadOnlyList<ReleaseInfo>> ListAsync(CancellationToken ct = default)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{Repository}/releases?per_page=100");
        request.Headers.Accept.ParseAdd("application/vnd.github+json");
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        AddUserAgent(request);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            throw new HttpRequestException($"GitHub answered {(int)response.StatusCode} for {Repository}'s releases.", null, response.StatusCode);
        var body = await response.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);
        return Parse(JsonSerializer.Deserialize(body, ReleaseFeedJson.Default.GitHubReleaseArray) ?? []);
    }

    internal static List<ReleaseInfo> Parse(IEnumerable<GitHubRelease> releases)
    {
        var result = new List<ReleaseInfo>();
        foreach (var r in releases)
        {
            if (r.Draft || r.TagName is null || !Uri.TryCreate(r.HtmlUrl, UriKind.Absolute, out var page)) continue;
            var assets = new List<ReleaseAsset>();
            foreach (var a in r.Assets ?? [])
            {
                if (a.Name is null || !Uri.TryCreate(a.BrowserDownloadUrl, UriKind.Absolute, out var url)) continue;
                var digest = a.Digest is { } d && d.StartsWith("sha256:", StringComparison.Ordinal) ? d["sha256:".Length..].ToLowerInvariant() : null;
                assets.Add(new ReleaseAsset(a.Name, url, a.Size, digest));
            }
            foreach (var product in Products(r.TagName))
            {
                var info = new ReleaseInfo(r.TagName, product.Product, product.Version, page, assets);
                // A pre-split release counts only for a product it really carries.
                if (!product.Legacy || info.Payload is not null) result.Add(info);
            }
        }
        return result;
    }

    private static IEnumerable<(ReleaseProduct Product, SemVersion Version, bool Legacy)> Products(string tag)
    {
        if (tag.StartsWith("app-v", StringComparison.Ordinal) && SemVersion.TryParse(tag[5..], out var app))
            yield return (ReleaseProduct.App, app, false);
        else if (tag.StartsWith("addon-v", StringComparison.Ordinal) && SemVersion.TryParse(tag[7..], out var addon))
            yield return (ReleaseProduct.Addon, addon, false);
        else if (tag.StartsWith('v') && SemVersion.TryParse(tag[1..], out var both))
        {
            yield return (ReleaseProduct.App, both, true);
            yield return (ReleaseProduct.Addon, both, true);
        }
    }

    /// <summary>The newest release of a product that has its payload; prereleases only when asked for.</summary>
    public static ReleaseInfo? Latest(IEnumerable<ReleaseInfo> releases, ReleaseProduct product, bool includePrereleases = false) =>
        releases.Where(r => r.Product == product && r.Payload is not null && (includePrereleases || !r.Version.IsPrerelease))
            .OrderByDescending(r => r.Version)
            .FirstOrDefault();

    /// <summary>
    /// Downloads a release's payload to <paramref name="path"/> and checks its SHA-256 against the digest
    /// GitHub reports for the asset, or the release's SHA256SUMS.txt when there is none. A mismatch deletes
    /// the file and throws.
    /// </summary>
    public async Task DownloadPayloadAsync(ReleaseInfo release, string path, CancellationToken ct = default)
    {
        var asset = release.Payload ?? throw new InvalidOperationException($"{release.Tag} has no {release.Product} payload.");
        var expected = asset.Sha256 ?? await ChecksumFromSumsAsync(release, asset.Name, ct).ConfigureAwait(false)
            ?? throw new InvalidOperationException($"{release.Tag} publishes no SHA-256 for {asset.Name}.");
        string actual;
        try
        {
            using (var request = new HttpRequestMessage(HttpMethod.Get, asset.Url))
            {
                request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/octet-stream"));
                AddUserAgent(request);
                using var response = await http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                response.EnsureSuccessStatusCode();
                await using var source = await response.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
                await using var target = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, FileOptions.Asynchronous);
                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                var buffer = new byte[81920];
                long total = 0;
                int read;
                while ((read = await source.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                {
                    total += read;
                    if (total > MaxDownloadBytes) throw new InvalidOperationException($"{asset.Name} is larger than expected.");
                    hash.AppendData(buffer, 0, read);
                    await target.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                }
                actual = Convert.ToHexStringLower(hash.GetHashAndReset());
            }
            if (!string.Equals(actual, expected, StringComparison.Ordinal))
                throw new InvalidOperationException($"Checksum mismatch for {asset.Name}: the download is not the file {release.Tag} published.");
        }
        catch
        {
            File.Delete(path);
            throw;
        }
    }

    private async Task<string?> ChecksumFromSumsAsync(ReleaseInfo release, string name, CancellationToken ct)
    {
        var sums = release.Assets.FirstOrDefault(a => string.Equals(a.Name, "SHA256SUMS.txt", StringComparison.Ordinal));
        if (sums is null) return null;
        using var request = new HttpRequestMessage(HttpMethod.Get, sums.Url);
        AddUserAgent(request);
        using var response = await http.SendAsync(request, ct).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        var text = await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false);
        foreach (var line in text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            // sha256sum format: "<hex>  <name>" (a "*" before the name marks binary mode).
            var parts = line.Split(' ', 2, StringSplitOptions.TrimEntries);
            if (parts.Length == 2 && parts[0].Length == 64 && string.Equals(parts[1].TrimStart('*'), name, StringComparison.Ordinal))
                return parts[0].ToLowerInvariant();
        }
        return null;
    }

    private static void AddUserAgent(HttpRequestMessage request) =>
        request.Headers.UserAgent.Add(new ProductInfoHeaderValue("Spanreed", SpanreedVersion.Value));
}

internal sealed class GitHubRelease
{
    public string? TagName { get; set; }
    public bool Draft { get; set; }
    public bool Prerelease { get; set; }
    public string? HtmlUrl { get; set; }
    public List<GitHubAsset>? Assets { get; set; }
}

internal sealed class GitHubAsset
{
    public string? Name { get; set; }
    public string? BrowserDownloadUrl { get; set; }
    public long Size { get; set; }
    public string? Digest { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.SnakeCaseLower)]
[JsonSerializable(typeof(GitHubRelease[]))]
internal sealed partial class ReleaseFeedJson : JsonSerializerContext;
