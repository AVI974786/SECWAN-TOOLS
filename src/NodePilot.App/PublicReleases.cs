using System;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace NodePilot.App;

internal sealed record PublicRelease(Version Version, Uri Page);

internal static class PublicReleases
{
    private static readonly Regex RepositoryPattern = new(@"\A[A-Za-z0-9][A-Za-z0-9-]{0,38}/[A-Za-z0-9_.-]{1,100}\z",
        RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
    private static readonly HttpClient Client = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = TimeSpan.FromSeconds(7),
        MaxResponseContentBufferSize = 512 * 1024
    };

    static PublicReleases()
    {
        using var stream = typeof(PublicReleases).Assembly.GetManifestResourceStream("NodePilot.Release.json")
            ?? throw new InvalidOperationException("Métadonnées NodePilot manquantes.");
        using var manifest = JsonDocument.Parse(stream);
        CurrentVersion = ParseVersion(manifest.RootElement.GetProperty("version").GetString())
            ?? throw new InvalidOperationException("Version NodePilot invalide.");
        var repository = manifest.RootElement.GetProperty("repository").GetString();
        Repository = IsRepository(repository) ? repository : null;
    }

    public static Version CurrentVersion { get; }
    public static string? Repository { get; }
    public static bool IsRepository(string? value) => value is not null && RepositoryPattern.IsMatch(value) &&
        value[(value.IndexOf('/') + 1)..] is not ("." or "..");

    public static async Task<PublicRelease?> LatestAsync(string repository, CancellationToken cancellation, HttpClient? transport = null)
    {
        if (!IsRepository(repository)) throw new ArgumentException("Dépôt GitHub invalide.", nameof(repository));
        using var request = new HttpRequestMessage(HttpMethod.Get, $"https://api.github.com/repos/{repository}/releases/latest");
        request.Headers.UserAgent.ParseAdd($"NodePilot/{CurrentVersion}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        request.Headers.Add("X-GitHub-Api-Version", "2022-11-28");
        using var response = await (transport ?? Client).SendAsync(request, cancellation).ConfigureAwait(false);
        if (response.StatusCode == HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(cancellation).ConfigureAwait(false);
        using var data = await JsonDocument.ParseAsync(stream, cancellationToken: cancellation).ConfigureAwait(false);
        var root = data.RootElement;
        if (root.ValueKind != JsonValueKind.Object ||
            !root.TryGetProperty("draft", out var draft) || draft.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("prerelease", out var prerelease) || prerelease.ValueKind != JsonValueKind.False ||
            !root.TryGetProperty("tag_name", out var tag) || tag.ValueKind != JsonValueKind.String ||
            tag.GetString() is not { } name || !name.StartsWith('v') ||
            ParseVersion(name[1..]) is not { } version)
            return null;

        var installer = $"NodePilot-{version}-x64.msi";
        if (!root.TryGetProperty("assets", out var assets) || assets.ValueKind != JsonValueKind.Array ||
            !assets.EnumerateArray().Any(asset => asset.ValueKind == JsonValueKind.Object &&
                Text(asset, "name") == installer && Text(asset, "state") == "uploaded"))
            return null;

        return new PublicRelease(version, new Uri($"https://github.com/{repository}/releases/tag/{name}"));
    }

    private static string? Text(JsonElement item, string property) =>
        item.TryGetProperty(property, out var value) && value.ValueKind == JsonValueKind.String ? value.GetString() : null;

    private static Version? ParseVersion(string? value) => Version.TryParse(value, out var version) && version.Build >= 0 &&
        version.Revision == -1 && version.ToString() == value ? version : null;
}
