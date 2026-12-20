using Oak.Application;
using System.Net;
using Xunit;

public sealed class UpdateTests
{
    [Theory]
    [InlineData("v0.6.0", "0.6.0-beta-rc1", false)]
    [InlineData("  V2.3  ", "2.2.9", true)]
    [InlineData("v1", "1.0.0", false)]
    [InlineData("1.10.1+build", "1.9.1", true)]
    [InlineData("1.2.2", "1.2.3", false)]
    [InlineData("vnightly", "nightly", false)]
    [InlineData("nightly", "stable", true)]
    [InlineData("1.2.3.4", "1.2.3", true)]
    [InlineData("1", "vdev", true)]
    public void MatchesRust(string remote, string current, bool expected) =>
        Assert.Equal(expected, UpdateCheck.Newer(remote, current));

    private sealed class Stub(string body, HttpStatusCode code = HttpStatusCode.OK) : HttpMessageHandler
    {
        public int Calls;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Calls++;
            Assert.Equal(HttpMethod.Get, request.Method);
            Assert.Equal(UpdateCheck.Endpoint, request.RequestUri!.AbsoluteUri);
            token.ThrowIfCancellationRequested();
            if (body == "offline") throw new HttpRequestException();
            return Task.FromResult(new HttpResponseMessage(code) { Content = new StringContent(body) });
        }
    }

    [Fact]
    public async Task NoContactWhenDisabled()
    {
        var handler = new Stub("offline");
        using var client = new HttpClient(handler);
        Assert.Null(await UpdateCheck.Fetch(client, false, default));
        Assert.Equal(0, handler.Calls);
        Assert.Null(await UpdateCheck.Fetch(client, true, new(true)));
        using var failure = new HttpClient(new Stub("{}", HttpStatusCode.BadGateway));
        Assert.Null(await UpdateCheck.Fetch(failure, true, default));
    }

    [Theory]
    [InlineData("offline")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("{}")]
    [InlineData("""{"version":null}""")]
    [InlineData("""{"version":" "}""")]
    [InlineData("""{"version":"0.0.1"}""")]
    [InlineData("""{"version":"99","notes":42}""")]
    public async Task IgnoreBadOrOldResponses(string body)
    {
        using var client = new HttpClient(new Stub(body));
        Assert.Null(await UpdateCheck.Fetch(client, true, default));
    }

    [Fact]
    public async Task OnlyDisplaysPlainText()
    {
        using var client = new HttpClient(new Stub("""{"version":"v99","notes":" **新版本** ","download_url":"file:///unexpected"}"""));
        Assert.Equal(new ReleaseNotice("v99", "**新版本**"), await UpdateCheck.Fetch(client, true, default));
        using var bare = new HttpClient(new Stub("""{"version":"99"}"""));
        Assert.Equal(new ReleaseNotice("99", ""), await UpdateCheck.Fetch(bare, true, default));
        Assert.Equal("https://www.oakvideoeditor.org/downloads", UpdateCheck.Downloads);
    }
}
