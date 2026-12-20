namespace Oak.Application;

/// <summary>Ephemeral PostgreSQL location. Do not log EngineUri or persist
/// the address in recent projects, error messages or workspace settings.</summary>
public sealed class PostgresLibrary
{
    internal string EngineUri { get; }
    private PostgresLibrary(string address) => EngineUri = address;
    /// <summary>Show the actual TLS destination without userinfo or query
    /// parameters. Use the same normalized host as the native connection.</summary>
    public string Destination
    {
        get
        {
            var uri = new Uri(EngineUri);
            return uri.Authority + uri.AbsolutePath;
        }
    }

    public override string ToString() => "PostgreSQL";

    // Only the dedicated preferences field can opt in to remembering a
    // server. Do not infer a safe address by stripping parts of a secret.
    public static void ValidateBookmark(string address)
    {
        var parsed = Parse(address);
        var authority = parsed.EngineUri["quercusdb+pg://".Length..].Split('/')[0];
        int at = authority.IndexOf('@');
        if (at >= 0 && Uri.UnescapeDataString(authority[..at]).Contains(':'))
            throw new ArgumentException("Do not save passwords in the library address", nameof(address));
    }

    public static PostgresLibrary WithPassword(string address, string password)
    {
        ValidateBookmark(address);
        if (string.IsNullOrEmpty(password)) return Parse(address);
        int at = address.IndexOf('@');
        if (at < 0 || at > address.IndexOf('/', address.IndexOf("://", StringComparison.Ordinal) + 3))
            throw new ArgumentException("Specify a username in the library address");
        return Parse(address.Insert(at, ":" + Uri.EscapeDataString(password)));
    }

    public static PostgresLibrary Parse(string address)
    {
        static ArgumentException Invalid() => new("Invalid PostgreSQL library address", "address");
        if (string.IsNullOrWhiteSpace(address) || address.Length > 8192 || address.Any(char.IsWhiteSpace)
            || address.Any(char.IsControl) || address.Contains('#') || address.Contains('\\')) throw Invalid();
        for (int i = 0; i < address.Length; i++)
            if (address[i] == '%' && (i + 2 >= address.Length || !Uri.IsHexDigit(address[i + 1]) || !Uri.IsHexDigit(address[i + 2])))
                throw Invalid();
        int separator = address.IndexOf("://", StringComparison.Ordinal);
        if (separator < 0 || address[..separator].ToLowerInvariant() is not ("postgresql" or "postgres" or "quercusdb+pg"))
            throw Invalid();
        string body = address[(separator + 3)..];
        int slash = body.IndexOf('/');
        if (slash <= 0 || body[..slash].Contains('?') || body[..slash].EndsWith(':') || body[..slash].Count(c => c == '@') > 1 ||
            !Uri.TryCreate("postgresql://" + body, UriKind.Absolute, out var uri) ||
            uri.Host.Length == 0 || uri.Port == 0 || Uri.UnescapeDataString(body).Any(char.IsControl)) throw Invalid();
        var path = body[slash..].Split('?', 2);
        if (path[0].Length <= 1 || path[0].IndexOf('/', 1) >= 0 || Uri.UnescapeDataString(path[0][1..]) is "." or "..")
            throw Invalid();
        // Query keys such as host and ssl-mode override the authority in
        // SQLx. Accept only a single, explicit verified-TLS policy.
        if (path.Length == 2 && path[1] != "sslmode=verify-full") throw Invalid();
        try
        {
            var user = uri.GetComponents(UriComponents.UserInfo, UriFormat.UriEscaped);
            if (user.StartsWith(':') || (user.Length == 0 && body[..slash].Contains('@'))) throw Invalid();
            var host = uri.IdnHost;
            if (host.Contains('%') || host.Contains('/')) throw Invalid();
            if (uri.HostNameType == UriHostNameType.IPv6) host = "[" + host + "]";
            int port = uri.Port < 0 ? 5432 : uri.Port;
            string auth = user.Length == 0 ? "" : user + "@";
            return new($"quercusdb+pg://{auth}{host}:{port}{path[0]}?sslmode=verify-full");
        }
        catch (UriFormatException) { throw Invalid(); }
    }
}
