using System.Net;
using System.Text.Json;

namespace Oak.Application;

public enum RemoteLibraryFailure
{
    InvalidAddress, Unauthorized, Unavailable, Redirected, Rejected, InvalidResponse, Network,
}

/// <summary>The management service answer never becomes the login. Only a
/// PostgreSQL address for the exact requested user, without an embedded
/// password, is accepted, and the password the user typed is reused for the
/// direct database connection.</summary>
public sealed class RemoteLibraryException : Exception
{
    public RemoteLibraryFailure Kind { get; }
    internal RemoteLibraryException(RemoteLibraryFailure kind) : base(kind.ToString()) => Kind = kind;
}

/// <summary>Client half of the remote project library management service. The
/// service only hands out a library address; Oak always connects to the
/// database directly with <see cref="PostgresLibrary"/>.</summary>
public static class RemoteLibraryService
{
    public const string Route = "/api/v1/connect";

    /// <summary>Normalize the service base address. Only an http(s) origin
    /// without userinfo, query or fragment is accepted, so the login POST can
    /// only ever reach the typed host.</summary>
    public static string NormalizeAddress(string address)
    {
        static ArgumentException Invalid() => new("Invalid service address", nameof(address));
        if (string.IsNullOrWhiteSpace(address) || address.Length > 2048 || address.Trim().Length == 0 ||
            address.Any(char.IsControl) || address.Trim().Any(char.IsWhiteSpace)) throw Invalid();
        string trimmed = address.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) ||
            uri.Scheme is not ("http" or "https") || uri.Host.Length == 0 || uri.Port == 0 ||
            uri.UserInfo.Length != 0 || uri.Query.Length != 0 || uri.Fragment.Length != 0) throw Invalid();
        string host = uri.IdnHost;
        if (host.Contains('%') || host.Contains('/')) throw Invalid();
        if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host + "]";
        string root = uri.Scheme + "://" + host + (uri.IsDefaultPort ? "" : ":" + uri.Port);
        string path = uri.AbsolutePath.TrimEnd('/');
        return path.Length == 0 ? root : root + path;
    }

    public static Uri ConnectUri(string address) => new(NormalizeAddress(address) + Route);

    /// <summary>Plain http needs an explicit warning outside the local
    /// network; https always verifies the service certificate.</summary>
    public static Task<bool> NeedsInsecureWarningAsync(string address, CancellationToken token) =>
        NeedsInsecureWarningAsync(address, Dns.GetHostAddressesAsync, token);

    internal static async Task<bool> NeedsInsecureWarningAsync(string address,
        Func<string, CancellationToken, Task<IPAddress[]>> resolve, CancellationToken token)
    {
        var uri = new Uri(NormalizeAddress(address));
        if (uri.Scheme == "https") return false;
        if (IPAddress.TryParse(uri.IdnHost, out var ip)) return !PostgresLibrary.IsLocal(ip);
        var addresses = await resolve(uri.IdnHost, token);
        return addresses.Any(a => !PostgresLibrary.IsLocal(a));
    }

    /// <summary>POSTs the login to <see cref="Route"/> and returns the
    /// validated, password-free library address. The caller keeps the entered
    /// password and must build the connection with
    /// <see cref="PostgresLibrary.WithPassword"/>. Redirects are never
    /// followed: any 3xx is refused so the login body cannot cross hosts.</summary>
    public static async Task<string> FetchConnectionStringAsync(HttpClient http, string address,
        string username, string password, CancellationToken token)
    {
        string service = NormalizeAddress(address);
        if (username.Length == 0) throw new ArgumentException("Username required", nameof(username));
        using var request = new HttpRequestMessage(HttpMethod.Post, ConnectUri(service));
        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer))
        {
            writer.WriteStartObject();
            writer.WriteString("username", username);
            writer.WriteString("password", password);
            writer.WriteEndObject();
        }
        request.Content = new ByteArrayContent(buffer.ToArray());
        request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json")
            { CharSet = "utf-8" };
        HttpResponseMessage response;
        try
        {
            response = await http.SendAsync(request, token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new RemoteLibraryException(RemoteLibraryFailure.Network);
        }
        using (response)
        {
            int code = (int)response.StatusCode;
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
                throw new RemoteLibraryException(RemoteLibraryFailure.Unauthorized);
            if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                throw new RemoteLibraryException(RemoteLibraryFailure.Unavailable);
            if (code is >= 300 and < 400) throw new RemoteLibraryException(RemoteLibraryFailure.Redirected);
            if (code != 200) throw new RemoteLibraryException(RemoteLibraryFailure.Rejected);
            string? connectionString = await ReadConnectionString(response, token).ConfigureAwait(false);
            if (connectionString == null) throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse);
            try { return ValidateConnectionString(connectionString, username); }
            catch (ArgumentException) { throw new RemoteLibraryException(RemoteLibraryFailure.InvalidResponse); }
        }
    }

    private static async Task<string?> ReadConnectionString(HttpResponseMessage response, CancellationToken token)
    {
        // The answer is a tiny JSON document; never read an unbounded body.
        if (response.Content.Headers.ContentLength is > 8192)
            return null;
        byte[] bytes;
        try
        {
            bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception error) when (error is HttpRequestException or OperationCanceledException)
        {
            throw new RemoteLibraryException(RemoteLibraryFailure.Network);
        }
        if (bytes.Length > 8192) return null;
        try
        {
            using var json = JsonDocument.Parse(bytes);
            var root = json.RootElement;
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty("connection_string", out var field) ||
                field.ValueKind != JsonValueKind.String) return null;
            return field.GetString();
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Accept only the PostgreSQL schemes a server may hand out, a
    /// userinfo naming exactly <paramref name="username"/> and no embedded
    /// password, and the TLS policies <see cref="PostgresLibrary"/> allows.</summary>
    public static string ValidateConnectionString(string connectionString, string username)
    {
        static RemoteLibraryException Invalid() => new(RemoteLibraryFailure.InvalidResponse);
        if (string.IsNullOrWhiteSpace(connectionString) || connectionString.Length > 8192)
            throw new ArgumentException("Invalid connection string", nameof(connectionString));
        int separator = connectionString.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0 || connectionString[..separator].ToLowerInvariant() is not ("postgresql" or "postgres"))
            throw Invalid();
        PostgresLibrary parsed;
        try { parsed = PostgresLibrary.Parse(connectionString.Trim()); }
        catch (ArgumentException error) { throw new ArgumentException(error.Message, nameof(connectionString), error); }
        var uri = new Uri(parsed.EngineUri);
        string user = uri.GetComponents(UriComponents.UserInfo, UriFormat.UriEscaped);
        if (user.Length == 0 || Uri.UnescapeDataString(user).Contains(':') ||
            Uri.UnescapeDataString(user) != username) throw Invalid();
        return connectionString.Trim();
    }
}
