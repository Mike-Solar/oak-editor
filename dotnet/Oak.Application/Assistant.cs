using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Oak.Application;

public sealed class Assistant : IDisposable
{
    public const string Overview = "project.get_overview";
    public const string Media = "media.list_footage";
    private readonly HttpClient client;
    private readonly string model;
    public Uri Endpoint { get; }

    public static Uri ResolveEndpoint(string? configured)
    {
        string url = (configured?.Trim() is { Length: > 0 } custom ? custom : "https://token-plan-cn.xiaomimimo.com/v1").TrimEnd('/');
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.UserInfo != "" ||
            uri.Query != "" || uri.Fragment != "" ||
            !(uri.Scheme == "https" || uri.Scheme == "http" && uri.IsLoopback))
            throw new ArgumentException("OAK_AI_BASE_URL");
        return new Uri(url + "/chat/completions");
    }

    public Assistant(Func<string, string?> setting, HttpMessageHandler? transport = null)
    {
        string Value(string key, string fallback) => setting(key)?.Trim() is { Length: > 0 } value ? value : fallback;
        Endpoint = ResolveEndpoint(setting("OAK_AI_BASE_URL"));
        model = Value("OAK_AI_MODEL", "mimo-v2.6-flash");
        var key = Value("OAK_AI_API_KEY", "");
        if (key.Length == 0 || key.Any(c => c <= ' ' || c > '~')) throw new InvalidOperationException("AI_NOT_CONFIGURED");
        client = new HttpClient(transport ?? new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
        {
            Timeout = TimeSpan.FromSeconds(90), MaxResponseContentBufferSize = 1024 * 1024
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", key);
    }

    private static JsonObject Tool(string name)
    {
        using var input = typeof(Assistant).Assembly.GetManifestResourceStream(name)!;
        var schema = JsonNode.Parse(input)!.AsObject();
        string description = schema["description"]!.GetValue<string>();
        schema.Remove("description");
        schema.Remove("$schema");
        return new JsonObject
        {
            ["type"] = "function",
            ["function"] = new JsonObject { ["name"] = name, ["description"] = description, ["parameters"] = schema }
        };
    }

    // Each user message gets a fresh context and its own explicit sharing grants.
    public async Task<string> AskAsync(string prompt, bool overview, bool media,
        Func<string, string> read, CancellationToken cancel)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(prompt);
        if (prompt.Length > 8192) throw new ArgumentException("Prompt too long");
        cancel.ThrowIfCancellationRequested();
        // Freeze only the data granted for this prompt, before the first await.
        // An import or edit during a later round must not expand its scope.
        var snapshot = new Dictionary<string, string>();
        if (overview) snapshot.Add(Overview, read(Overview));
        if (media) snapshot.Add(Media, read(Media));
        var messages = new JsonArray(new JsonObject { ["role"] = "user", ["content"] = prompt });
        var body = new JsonObject { ["model"] = model, ["messages"] = messages };
        var tools = new JsonArray();
        if (overview) tools.Add((JsonNode)Tool(Overview));
        if (media) tools.Add((JsonNode)Tool(Media));
        if (tools.Count > 0) body["tools"] = tools;
        for (int turn = 0; turn < 4; turn++)
        {
            cancel.ThrowIfCancellationRequested();
            var payload = body.ToJsonString();
            if (Encoding.UTF8.GetByteCount(payload) > 512 * 1024) throw new InvalidDataException("Context too large");
            using var content = new StringContent(payload, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync(Endpoint, content, cancel);
            if (!response.IsSuccessStatusCode) throw new HttpRequestException($"HTTP {(int)response.StatusCode}");
            var json = JsonNode.Parse(await response.Content.ReadAsByteArrayAsync(cancel));
            if (json?["choices"] is not JsonArray { Count: > 0 } choices ||
                choices[0]?["message"] is not JsonObject message)
                throw new JsonException("Missing assistant message");
            if (message["tool_calls"] is not JsonArray { Count: > 0 } calls)
                return message["content"]?.GetValue<string>() is { Length: > 0 } answer
                    ? answer : throw new JsonException("Missing answer");
            if (calls.Count > 4 || turn == 3) throw new InvalidDataException("Tool limit reached");
            messages.Add((JsonNode)new JsonObject { ["role"] = "assistant", ["tool_calls"] = calls.DeepClone() });
            foreach (var call in calls)
            {
                cancel.ThrowIfCancellationRequested();
                var function = call?["function"];
                string? name = function?["name"]?.GetValue<string>();
                if (!(name == Overview && overview || name == Media && media))
                    throw new InvalidDataException("Tool unavailable");
                if (call?["id"]?.GetValue<string>() is not { Length: > 0 } id ||
                    call["type"]?.GetValue<string>() != "function" ||
                    JsonNode.Parse(function!["arguments"]?.GetValue<string>() ?? "null") is not JsonObject { Count: 0 })
                    throw new JsonException("Invalid tool call");
                messages.Add((JsonNode)new JsonObject { ["role"] = "tool", ["tool_call_id"] = id, ["content"] = snapshot[name] });
            }
        }
        throw new InvalidOperationException();
    }

    public void Dispose() => client.Dispose();
}

public sealed partial class ProjectDocument
{
    public string AssistantRead(string name)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        JsonNode result;
        if (name == Assistant.Media)
            result = MediaList()["footage"]!.DeepClone();
        else if (name == Assistant.Overview)
        {
            var sequences = new JsonArray();
            foreach (var seq in Sequences)
            {
                var data = Structure(seq)["sequence"]!.AsObject();
                data.Remove("duration", out var length);
                data["length"] = length;
                sequences.Add(data.DeepClone());
            }
            result = new JsonObject { ["name"] = session.ProjectName, ["dirty"] = dirty, ["sequences"] = sequences };
        }
        else throw new ArgumentException("Unknown tool");
        return new JsonObject { ["ok"] = true, ["result"] = result }.ToJsonString();
    }
}
