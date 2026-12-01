using System.Net.Http;
using System.Text.Json;

namespace Kroki.Core;

public sealed record UpdateInfo(string Tag, Version Version, string Url);

public static class Updater
{
    public const string Owner = "lordofsunshine";
    public const string Repository = "kroki";

    private static readonly HttpClient Http = CreateClient();

    public static string RepositoryUrl => $"https://github.com/{Owner}/{Repository}";

    public static string LatestReleaseUrl => $"{RepositoryUrl}/releases/latest";

    public static Version Current { get; } = CurrentVersion();

    public static string CurrentText => Text(Current);

    public static async Task<UpdateInfo?> CheckAsync(CancellationToken token)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get, $"https://api.github.com/repos/{Owner}/{Repository}/releases/latest");
            request.Headers.TryAddWithoutValidation("Accept", "application/vnd.github+json");
            using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, token);
            if (!response.IsSuccessStatusCode)
                return null;

            await using var stream = await response.Content.ReadAsStreamAsync(token);
            using var document = await JsonDocument.ParseAsync(stream, cancellationToken: token);
            var root = document.RootElement;
            if (IsTrue(root, "draft") || IsTrue(root, "prerelease"))
                return null;

            string tag = root.TryGetProperty("tag_name", out var tagNode) ? tagNode.GetString() ?? "" : "";
            var version = Parse(tag);
            if (version == null || version <= Current)
                return null;

            string url = root.TryGetProperty("html_url", out var urlNode) ? urlNode.GetString() ?? "" : "";
            if (url.Length == 0 || !url.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
                url = LatestReleaseUrl;
            return new UpdateInfo(tag, version, url);
        }
        catch (Exception)
        {
            return null;
        }
    }

    public static Version? Parse(string tag)
    {
        string value = tag.Trim().TrimStart('v', 'V');
        if (value.Length == 0)
            return null;
        string[] parts = value.Split('-', '+')[0].Split('.');
        if (parts.Length is < 2 or > 4)
            return null;
        int[] numbers = new int[parts.Length];
        for (int index = 0; index < parts.Length; index++)
        {
            if (!int.TryParse(parts[index], out numbers[index]) || numbers[index] < 0)
                return null;
        }
        return new Version(numbers[0], numbers[1], numbers.Length > 2 ? numbers[2] : 0);
    }

    private static HttpClient CreateClient()
    {
        var client = new HttpClient { Timeout = TimeSpan.FromSeconds(8) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("User-Agent", "KROKI-Updater");
        return client;
    }

    private static Version CurrentVersion()
    {
        var version = typeof(Updater).Assembly.GetName().Version;
        return version == null || version.Major == 0
            ? new Version(1, 0, 0)
            : new Version(version.Major, version.Minor, Math.Max(version.Build, 0));
    }

    private static string Text(Version version) =>
        $"{version.Major}.{version.Minor}.{Math.Max(version.Build, 0)}";

    private static bool IsTrue(JsonElement root, string name) =>
        root.TryGetProperty(name, out var node) && node.ValueKind == JsonValueKind.True;
}
