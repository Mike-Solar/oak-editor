using System.Globalization;
using System.Text.Json;

namespace Oak.Application;

public sealed record ReleaseNotice(string Version, string Notes);

/// <summary>Use the Rust editor's release comparison, including its numeric
/// core rule for prereleases. A release response never chooses the URL opened
/// by the Downloads button.</summary>
public static class UpdateCheck
{
    public const string Endpoint = "https://www.oakvideoeditor.org/api/v1/update/latest";
    public const string Downloads = "https://www.oakvideoeditor.org/downloads";
    public static string Current => typeof(UpdateCheck).Assembly.GetName().Version!.ToString(3);

    private static (ulong, ulong, ulong)? Core(string version)
    {
        var text = version.Trim();
        if (text.StartsWith('v') || text.StartsWith('V')) text = text[1..];
        var parts = text.Split(['-', '+'], 2)[0].Split('.');
        if (parts.Length > 3) return null;
        Span<ulong> values = stackalloc ulong[3];
        values.Clear();
        for (int i = 0; i < parts.Length; i++)
            if (!ulong.TryParse(parts[i].Trim(), NumberStyles.None, CultureInfo.InvariantCulture, out values[i]))
                return null;
        return (values[0], values[1], values[2]);
    }

    public static bool Newer(string remote, string current) =>
        Core(remote) is { } left && Core(current) is { } right ? left.CompareTo(right) > 0 :
            remote.Trim().TrimStart('v', 'V') != current.Trim().TrimStart('v', 'V');

    public static async Task<ReleaseNotice?> Fetch(HttpClient client, bool enabled, CancellationToken token)
    {
        if (!enabled) return null;
        try
        {
            using var response = await client.GetAsync(Endpoint, token).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode) return null;
            using var body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false));
            var root = body.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var tag) ||
                tag.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(tag.GetString())) return null;
            string version = tag.GetString()!.Trim();
            if (!Newer(version, Current)) return null;
            string notes = "";
            if (root.TryGetProperty("notes", out var text))
            {
                if (text.ValueKind != JsonValueKind.String) return null;
                notes = text.GetString()!.Trim();
            }
            return new(version, notes);
        }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException or IOException or JsonException)
        { return null; }
    }
}
