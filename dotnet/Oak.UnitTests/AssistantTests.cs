using Oak.Application;
using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using Xunit;

public sealed class AssistantTests
{
    private sealed class Stub(Func<JsonNode, string> respond, HttpStatusCode status = HttpStatusCode.OK) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            Assert.Equal("Bearer local-fixture", request.Headers.Authorization!.ToString());
            Assert.Equal("https://example.invalid/v1/chat/completions", request.RequestUri!.AbsoluteUri);
            var data = JsonNode.Parse(await request.Content!.ReadAsStringAsync(token))!;
            Assert.Equal("fixture", data["model"]!.GetValue<string>());
            return new HttpResponseMessage(status) { Content = new StringContent(respond(data)) };
        }
    }

    private static Assistant Open(Stub stub) => new(key => key switch
    {
        "OAK_AI_API_KEY" => " local-fixture ",
        "OAK_AI_BASE_URL" => "https://example.invalid/v1/",
        _ => "fixture"
    }, stub);

    private const string Text = """{"choices":[{"message":{"content":"回复"}}]}""";
    private static string Calls(string name, string args = "{}") =>
        """{"choices":[{"message":{"tool_calls":[{"id":"a","type":"function","function":{"name":"NAME","arguments":"ARGS"}}]}}]}"""
            .Replace("NAME", name).Replace("ARGS", args);

    [Fact]
    public async Task ImageEscapingDoesNotConsumeTextBudgetAndHistoryIsBounded()
    {
        var image = Enumerable.Repeat((byte)251, 800000).ToArray();
        using var service = Open(new Stub(data =>
        {
            var messages = data["messages"]!.AsArray();
            Assert.Equal(25, messages.Count);
            Assert.Equal("8", messages[0]!["content"]!.GetValue<string>());
            Assert.Equal("assistant", messages[1]!["role"]!.GetValue<string>());
            Assert.Contains(Convert.ToBase64String(image), messages.Last()!["content"]!.AsArray().Last()!["image_url"]!["url"]!.GetValue<string>());
            return Text;
        }));
        var prior = Enumerable.Range(0, 20).Select(i => new AssistantTurn(i.ToString(), "reply", [], 0)).ToArray();
        Assert.Equal("回复", await service.AskAsync("next", false, false, _ => "", default,
            history: prior, frames: [new("00:00:00:00", image)]));
    }

    [Fact]
    public async Task OversizedToolResultKeepsReceiptAndReportsInvocation()
    {
        var events = new List<(string, bool?)>();
        int round = 0;
        using var service = Open(new Stub(data =>
        {
            if (++round == 1) return Calls("project_get_overview");
            var receipt = data["messages"]!.AsArray().Last()!;
            Assert.Equal("a", receipt["tool_call_id"]!.GetValue<string>());
            Assert.True(JsonNode.Parse(receipt["content"]!.GetValue<string>())!["truncated"]!.GetValue<bool>());
            return Text;
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => new string('字', 200000), default,
            toolStatus: (name, ok) => events.Add((name, ok))));
        Assert.Equal(new (string, bool?)[] { ("project_get_overview", null), ("project_get_overview", true) }, events);
    }

    [Theory]
    [InlineData("file:///tmp/oak")]
    [InlineData("http://example.invalid")]
    [InlineData("https://user@example.invalid")]
    [InlineData("https://example.invalid/?q=1")]
    [InlineData("https://example.invalid/#part")]
    [InlineData("bad")]
    public void RejectsUnsafeEndpoints(string url) =>
        Assert.Throws<ArgumentException>(() => new Assistant(_ => url));

    [Theory]
    [InlineData(null)]
    [InlineData(" ")]
    [InlineData("bad\nkey")]
    public void MissingOrInvalidKey(string? key) =>
        Assert.Throws<InvalidOperationException>(() => new Assistant(k => k == "OAK_AI_API_KEY" ? key : null));

    [Fact]
    public void SupportsLocalEndpointWithoutDisplayingKey()
    {
        using var client = new Assistant(k => k == "OAK_AI_BASE_URL" ? "http://127.0.0.1:8444" : "local-fixture");
        Assert.Equal(8444, client.Endpoint.Port);
        Assert.DoesNotContain("local-fixture", client.ToString());
    }

    [Fact]
    public async Task ChatDoesNotSendContextByDefault()
    {
        using var client = Open(new(data =>
        {
            Assert.Null(data["tools"]);
            Assert.Single(data["messages"]!.AsArray());
            return Text;
        }));
        Assert.Equal("回复", await client.AskAsync("hello", false, false, _ => throw new Exception(), default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AskAsync(" ", true, true, _ => "", default));
        await Assert.ThrowsAsync<ArgumentException>(() => client.AskAsync(new string('a', 8193), true, true, _ => "", default));
        await Assert.ThrowsAsync<OperationCanceledException>(() => client.AskAsync("a", true, true, _ => "", new(true)));
    }

    [Theory]
    [InlineData(Assistant.Overview)]
    [InlineData(Assistant.Media)]
    [InlineData(Assistant.Nodes)]
    public async Task GrantsExactlyOneRead(string name)
    {
        int round = 0;
        using var client = Open(new(data =>
        {
            var tool = Assert.Single(data["tools"]!.AsArray())!["function"]!;
            Assert.Equal(name.Replace('.', '_'), tool["name"]!.GetValue<string>());
            Assert.False(tool["parameters"]!["additionalProperties"]!.GetValue<bool>());
            if (name == Assistant.Nodes) Assert.Empty(tool["parameters"]!["properties"]!.AsObject());
            if (round++ == 0) return Calls(name);
            var messages = data["messages"]!.AsArray();
            Assert.Equal("a", messages[2]!["tool_call_id"]!.GetValue<string>());
            Assert.Equal(name, messages[2]!["content"]!.GetValue<string>());
            return Text;
        }));
        Assert.Equal("回复", await client.AskAsync("test", name == Assistant.Overview, name == Assistant.Media, n => n, default, nodes: name == Assistant.Nodes));
        Assert.Equal(2, round);
    }

    [Theory]
    [InlineData(Assistant.Overview)]
    [InlineData(Assistant.Media)]
    [InlineData(Assistant.Nodes)]
    [InlineData("timeline.add_track")]
    public async Task RefusesUnadvertisedCalls(string name)
    {
        using var client = Open(new(_ => Calls(name)));
        await Assert.ThrowsAsync<InvalidDataException>(() => client.AskAsync("test", false, false, _ => throw new Exception(), default));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("{\"choices\":[]}")]
    [InlineData("{\"choices\":[{}]}")]
    [InlineData("{\"choices\":[{\"message\":{}}]}")]
    [InlineData("!")]
    public async Task InvalidResponsesFail(string response)
    {
        using var client = Open(new(_ => response));
        await Assert.ThrowsAnyAsync<JsonException>(() => client.AskAsync("test", false, false, _ => "", default));
    }

    [Theory]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"id":"","type":"function"}""")]
    [InlineData("""{"id":"1","type":"function","function":null}""")]
    [InlineData("""{"id":"1","type":"function","function":{"name":"node.list_types"}}""")]
    [InlineData("""{"id":"1","type":"function","function":{"name":"node.list_types","arguments":"[]"}}""")]
    [InlineData("""{"id":"1","type":"other","function":{"name":"node.list_types","arguments":"{}"}}""")]
    public async Task MalformedCatalogRequestsDoNotSendAResult(string call)
    {
        int requests = 0;
        using var client = Open(new(_ =>
        {
            requests++;
            return """{"choices":[{"message":{"tool_calls":[CALL]}}]}""".Replace("CALL", call);
        }));
        await Assert.ThrowsAsync<JsonException>(() =>
            client.AskAsync("list", false, false, _ => "catalog", default, nodes: true));
        Assert.Equal(1, requests);
    }

    [Fact]
    public async Task DelayedCallsSeeOnlyTheGrantedSnapshot()
    {
        string current = "before";
        int calls = 0;
        using var delayed = Open(new(data =>
        {
            current = "after";
            if (++calls <= 2) return Calls(Assistant.Media);
            var history = data["messages"]!.AsArray();
            Assert.Equal("before", history[2]!["content"]!.GetValue<string>());
            Assert.Equal("before", history[4]!["content"]!.GetValue<string>());
            return Text;
        }));
        var reads = new List<string>();
        await delayed.AskAsync("test", false, true, tool => { reads.Add(tool); return current; }, default);
        Assert.Equal([Assistant.Media], reads);
    }

    [Fact]
    public async Task EnforcesLimitsAndDoesNotEchoProviderErrors()
    {
        using var loop = Open(new(_ => Calls(Assistant.Media)));
        int count = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => loop.AskAsync("test", true, true, _ => (++count).ToString(), default));
        Assert.Equal(2, count);
        await Assert.ThrowsAsync<InvalidDataException>(() => loop.AskAsync("test", true, true, _ => new string('x', 524288), default));
        using var invalid = Open(new(_ => Calls(Assistant.Overview, "[]")));
        await Assert.ThrowsAsync<JsonException>(() => invalid.AskAsync("test", true, true, _ => "", default));
        using var failure = Open(new(_ => "local-fixture", HttpStatusCode.Forbidden));
        var error = await Assert.ThrowsAsync<HttpRequestException>(() => failure.AskAsync("test", false, false, _ => "", default));
        Assert.Equal("HTTP 403", error.Message);
    }

    [Theory]
    [InlineData(false, 0)]
    [InlineData(true, 1)]
    public async Task RequiresOverviewAndAllowsOnlyOneProposal(bool overview, int expected)
    {
        int proposals = 0;
        using var client = Open(new(data =>
        {
            if (!overview) Assert.Null(data["tools"]);
            else
            {
                var append = data["tools"]![1]!["function"]!;
                Assert.Equal("timeline_add_track", append["name"]!.GetValue<string>());
                Assert.Contains("appending", append["description"]!.GetValue<string>());
                Assert.Equal("type", Assert.Single(append["parameters"]!["properties"]!.AsObject()).Key);
            }
            return Calls(EditProposal.Add);
        }));
        await Assert.ThrowsAsync<InvalidDataException>(() =>
            client.AskAsync("test", overview, false, n => n, default, (_, _) => proposals++));
        Assert.Equal(expected, proposals);
    }

    [Fact]
    public async Task ExtendedModeFinishesWithAToolFreeSummaryAfterBudget()
    {
        int requests = 0;
        using var service = Open(new(data =>
        {
            requests++;
            if (data["tools"] != null) return Calls(ExampleMcpTools.ProjectInfo);
            Assert.Contains("Summarize", data["messages"]!.AsArray().Last()!["content"]!.GetValue<string>());
            return Text;
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => "{}", default, extended: true));
        Assert.Equal(13, requests);
    }

    [Fact]
    public async Task ExtendedModeCanReadFiveToolsInOneRound()
    {
        int rounds = 0;
        using var service = Open(new(data =>
        {
            if (++rounds > 1)
            {
                Assert.Equal(5, data["messages"]!.AsArray().Count(m => m!["role"]!.GetValue<string>() == "tool"));
                return Text;
            }
            var result = JsonNode.Parse(Calls(ExampleMcpTools.TimelineGet))!;
            var calls = result["choices"]![0]!["message"]!["tool_calls"]!.AsArray();
            for (int i = 0; i < 4; i++)
            {
                var next = calls[0]!.DeepClone();
                next["id"] = $"call{i}";
                calls.Add(next);
            }
            return result.ToJsonString();
        }));
        Assert.Equal("回复", await service.AskAsync("test", true, false, _ => "{}", default, extended: true));
        Assert.Equal(2, rounds);
    }
}
