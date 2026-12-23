using System.Net;
using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class RemoteLibraryServiceTests
{
    private sealed class StubHandler : HttpMessageHandler
    {
        public HttpRequestMessage? Request;
        public string? Body;
        public HttpStatusCode Status = HttpStatusCode.OK;
        public string Response = "";
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Request = request;
            Body = request.Content == null ? null : await request.Content.ReadAsStringAsync(cancellationToken);
            return new HttpResponseMessage(Status) { Content = new StringContent(Response) };
        }
    }

    private static async Task<RemoteLibraryException> FetchFailsAsync(HttpStatusCode status, string body)
    {
        var handler = new StubHandler { Status = status, Response = body };
        var ex = await Assert.ThrowsAsync<RemoteLibraryException>(() =>
            RemoteLibraryService.FetchConnectionStringAsync(new HttpClient(handler), "https://svc.example.com",
                "alice", "s3cret", default));
        Assert.DoesNotContain("s3cret", ex.Message);
        return ex;
    }

    [Theory]
    [InlineData("https://svc.example.com", "https://svc.example.com")]
    [InlineData("https://svc.example.com/", "https://svc.example.com")]
    [InlineData("http://10.0.0.8:8080", "http://10.0.0.8:8080")]
    [InlineData("HTTPS://svc.example.com/Base/", "https://svc.example.com/Base")]
    [InlineData("https://svc.example.com:443", "https://svc.example.com")]
    [InlineData("http://[::1]:8080/", "http://[::1]:8080")]
    public void NormalizesServiceAddresses(string input, string expected) =>
        Assert.Equal(expected, RemoteLibraryService.NormalizeAddress(input));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("svc.example.com")]
    [InlineData("postgres://u@h/db")]
    [InlineData("quercusdb+pg://u@h/db")]
    [InlineData("ftp://svc.example.com")]
    [InlineData("https://user@svc.example.com")]
    [InlineData("https://user:pass@svc.example.com")]
    [InlineData("https://svc.example.com/?next=https://evil.example")]
    [InlineData("https://svc.example.com/#fragment")]
    [InlineData("https://svc.example.com/has space")]
    public void RejectsUnexpectedServiceAddresses(string? input)
    {
        var ex = Assert.Throws<ArgumentException>(() => RemoteLibraryService.NormalizeAddress(input!));
        Assert.DoesNotContain("pass", ex.Message);
    }

    [Fact]
    public async Task PostsLoginToServiceRoute()
    {
        var handler = new StubHandler
        {
            Response = """{"connection_string":"postgresql://alice@db.internal:5432/projects"}""",
        };
        string result = await RemoteLibraryService.FetchConnectionStringAsync(new HttpClient(handler),
            "https://svc.example.com/base/", "alice", "s3cret", default);
        Assert.Equal("postgresql://alice@db.internal:5432/projects", result);
        Assert.NotNull(handler.Request);
        Assert.Equal(HttpMethod.Post, handler.Request!.Method);
        Assert.Equal("https://svc.example.com/base/api/v1/connect", handler.Request.RequestUri!.ToString());
        Assert.Equal("application/json", handler.Request.Content!.Headers.ContentType!.MediaType);
        using var body = System.Text.Json.JsonDocument.Parse(handler.Body!);
        Assert.Equal("alice", body.RootElement.GetProperty("username").GetString());
        Assert.Equal("s3cret", body.RootElement.GetProperty("password").GetString());
        Assert.Equal(2, body.RootElement.EnumerateObject().Count());
    }

    [Fact]
    public async Task ReturnedAddressConnectsDirectlyWithEnteredPassword()
    {
        var handler = new StubHandler
        {
            Response = """{"connection_string":"postgresql://alice@db.internal/projects?sslmode=verify-full"}""",
        };
        string location = await RemoteLibraryService.FetchConnectionStringAsync(new HttpClient(handler),
            "https://svc.example.com", "alice", "p@ss:word", default);
        var connection = PostgresLibrary.WithPassword(location, "p@ss:word");
        Assert.Equal("db.internal:5432/projects", connection.Destination);
        using var target = new LibraryTarget(connection);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream))
        {
            target.WriteLocation(writer);
            stream.Position = 0;
            using var reader = new BinaryReader(stream);
            Assert.Equal("quercusdb+pg://alice:p%40ss%3Aword@db.internal:5432/projects?sslmode=verify-full",
                reader.ReadString());
        }
    }

    [Theory]
    [InlineData(HttpStatusCode.Unauthorized)]
    [InlineData(HttpStatusCode.Forbidden)]
    public async Task LoginFailuresMapToUnauthorized(HttpStatusCode status) =>
        Assert.Equal(RemoteLibraryFailure.Unauthorized,
            (await FetchFailsAsync(status, "")).Kind);

    [Fact]
    public async Task MaintenanceMapsToUnavailable() =>
        Assert.Equal(RemoteLibraryFailure.Unavailable,
            (await FetchFailsAsync(HttpStatusCode.ServiceUnavailable, "")).Kind);

    [Theory]
    [InlineData(HttpStatusCode.MovedPermanently)]
    [InlineData(HttpStatusCode.Found)]
    [InlineData(HttpStatusCode.TemporaryRedirect)]
    public async Task RedirectsAreNeverFollowed(HttpStatusCode status) =>
        Assert.Equal(RemoteLibraryFailure.Redirected,
            (await FetchFailsAsync(status, """{"connection_string":"postgresql://alice@h/db"}""")).Kind);

    [Fact]
    public async Task OtherStatusesMapToRejected() =>
        Assert.Equal(RemoteLibraryFailure.Rejected,
            (await FetchFailsAsync(HttpStatusCode.InternalServerError, "")).Kind);

    [Theory]
    [InlineData("not json")]
    [InlineData("""{"other":1}""")]
    [InlineData("""{"connection_string":123}""")]
    [InlineData("""{"connection_string":null}""")]
    [InlineData("""{"connection_string":""}""")]
    public async Task MalformedAnswersMapToInvalidResponse(string body) =>
        Assert.Equal(RemoteLibraryFailure.InvalidResponse,
            (await FetchFailsAsync(HttpStatusCode.OK, body)).Kind);

    [Theory]
    [InlineData("""{"connection_string":"http://alice@h/db"}""")]
    [InlineData("""{"connection_string":"https://alice@h/db"}""")]
    [InlineData("""{"connection_string":"quercusdb+pg://alice@h/db"}""")]
    [InlineData("""{"connection_string":"file:///tmp/db"}""")]
    [InlineData("""{"connection_string":"postgresql://alice:s3cret@h/db"}""")]
    [InlineData("""{"connection_string":"postgresql://alice%3As3cret@h/db"}""")]
    [InlineData("""{"connection_string":"postgresql://alice:@h/db"}""")]
    [InlineData("""{"connection_string":"postgresql://bob@h/db"}""")]
    [InlineData("""{"connection_string":"postgresql://h/db"}""")]
    [InlineData("""{"connection_string":"postgresql://alice@h/"}""")]
    [InlineData("""{"connection_string":"postgresql://alice@h/db?project=secret"}""")]
    public async Task UntrustedAnswersAreRefused(string body)
    {
        var ex = await FetchFailsAsync(HttpStatusCode.OK, body);
        Assert.Equal(RemoteLibraryFailure.InvalidResponse, ex.Kind);
    }

    [Fact]
    public void ValidationRejectsUnexpectedSchemes() =>
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("http://alice@h/db", "alice"));

    [Fact]
    public void ValidationAcceptsOnlyTheRequestedUser()
    {
        Assert.Equal("postgres://alice@h/db",
            RemoteLibraryService.ValidateConnectionString("postgres://alice@h/db", "alice"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://alice@h/db", "bob"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://h/db", "alice"));
        Assert.Throws<RemoteLibraryException>(() =>
            RemoteLibraryService.ValidateConnectionString("postgres://alice:p@h/db", "alice"));
    }

    [Theory]
    [InlineData("https://svc.example.com", false)]
    [InlineData("http://127.0.0.1", false)]
    [InlineData("http://10.1.2.3", false)]
    [InlineData("http://192.168.0.9", false)]
    [InlineData("http://[::1]", false)]
    [InlineData("http://[fd00::9]", false)]
    [InlineData("http://203.0.113.7", true)]
    [InlineData("http://[2001:db8::7]", true)]
    public async Task PlainHttpWarnsOnlyOutsideTheLocalNetwork(string service, bool warn)
    {
        Assert.False(await RemoteLibraryService.NeedsInsecureWarningAsync("https://svc.example.com",
            (_, _) => throw new InvalidOperationException("https must not resolve"), default));
        Assert.Equal(warn, await RemoteLibraryService.NeedsInsecureWarningAsync(service, (_, _) =>
            Task.FromResult(Array.Empty<System.Net.IPAddress>()), default));
    }

    [Fact]
    public async Task WarningChecksEveryResolvedAddress()
    {
        var local = System.Net.IPAddress.Parse("10.0.1.2");
        var external = System.Net.IPAddress.Parse("203.0.113.7");
        Assert.False(await RemoteLibraryService.NeedsInsecureWarningAsync("http://svc.internal",
            (_, _) => Task.FromResult(new[] { local }), default));
        Assert.True(await RemoteLibraryService.NeedsInsecureWarningAsync("http://svc.internal",
            (_, _) => Task.FromResult(new[] { local, external }), default));
    }

    [Fact]
    public void ServicePasswordKeyIsBoundToAddressAndUsername()
    {
        string key = PostgresPasswords.ServiceKey("https://svc.example.com", "alice");
        Assert.Equal(key, PostgresPasswords.ServiceKey("https://svc.example.com/", "alice"));
        Assert.Equal(key, PostgresPasswords.ServiceKey("https://svc.example.com:443", "alice"));
        foreach (var other in new[]
        {
            PostgresPasswords.ServiceKey("https://svc.example.com", "bob"),
            PostgresPasswords.ServiceKey("https://svc.example.com/base", "alice"),
            PostgresPasswords.ServiceKey("http://svc.example.com", "alice"),
            PostgresPasswords.ServiceKey("https://svc.example.com:8443", "alice"),
            PostgresPasswords.ServiceKey("https://other.example.com", "alice"),
        })
            Assert.NotEqual(key, other);
        Assert.Throws<ArgumentException>(() => PostgresPasswords.ServiceKey("https://svc.example.com", ""));
        Assert.Throws<ArgumentException>(() =>
            PostgresPasswords.ServiceKey("https://svc.example.com", "bad\u0001name"));
        Assert.Throws<ArgumentException>(() => PostgresPasswords.ServiceKey("postgres://u@h/db", "alice"));
    }

    [Fact]
    public void ServiceBookmarkRoundTripsWithoutSecrets()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            string file = Path.Combine(directory.FullName, "settings.json");
            var settings = new EditorPreferences(StartWithPostgres: true, LibraryService: "https://svc.example.com");
            settings.Save(file);
            Assert.Equal(settings, EditorPreferences.Read(file));
            string json = File.ReadAllText(file);
            Assert.Contains("\"libraryService\":\"https://svc.example.com\"", json);
            foreach (string invalid in new[]
            {
                "postgres://u@h/db", "https://u:p@svc.example.com", "https://svc.example.com/?x=1",
                "ftp://svc.example.com", "https://svc.example.com/#f",
            })
                Assert.Throws<ArgumentException>(() => (settings with { LibraryService = invalid }).Save(file));
            Assert.Equal(settings, EditorPreferences.Read(file));
        }
        finally { directory.Delete(true); }
    }
}
