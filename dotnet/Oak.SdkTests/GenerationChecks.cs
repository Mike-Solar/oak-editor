using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class GenerationChecks
{
    // A fake service returns real encoded media. Keep the native import, frame
    // lookup, placement and undo paths intact, with no network or paid calls.
    public static void Run(string png, string mp4) => SpeechChecks.RunOnEditorThread(async root =>
    {
        using var doc = new ProjectDocument(EditorSession.Create(), root);
        doc.Create(new Sequence(0, "AI tools", 64, 32, new Rational(30, 1)));
        var tools = new AutonomousTools(doc, doc.Sequences.Single(), false, false);
        if (tools.OpenAITools().ToJsonString().Contains("generate_image")) throw new Exception("Unexpected generation");
        var p = new GenerationProfile("openai", "https://example.invalid/v1", "demo", "fake-key");
        int submitted = 0;
        tools.EnableGeneration(new(p, p), root, (profile, request, token) =>
        {
            if (request.Video != (request.Reference != null)) throw new Exception("Wrong reference");
            submitted++;
            return Task.FromResult<byte[]?>(File.ReadAllBytes(request.Video ? mp4 : png));
        }, (frame, token) => Task.FromResult(new AssistantFrame("0", File.ReadAllBytes(png))));
        Task<JsonObject> Call(string name, JsonObject args) => tools.CallAsync(name, args);
        try { await Call("generate_image", new() { ["prompt"] = "shot", ["url"] = "file:///test" }); throw new Exception("URL accepted"); }
        catch (System.Text.Json.JsonException) { }
        var chat = new GenerationChat(root);
        using var assistant = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", chat);
        var answer = await assistant.AskAsync("Create and animate a still", true, false, doc.AssistantRead,
            default, extended: true, autonomous: tools);
        if (answer != "Done" || submitted != 2 || doc.Sources.Count != 2 || chat.Video == null)
            throw new Exception("Import failed or leaked a path");
        tools.Call("track_add", new() { ["kind"] = "video" });
        tools.Call("clip_place", new() { ["footage"] = chat.Video, ["start"] = 0, ["end"] = .5 });
        if (!doc.Tracks(doc.Sequences.Single().Id).Any(t => t.Blocks.Any(b => b.IsClip)))
            throw new Exception("Missing generated clip");
        tools.Call("undo", new());
        tools.Call("undo", new());
        tools.Call("undo", new());
        if (doc.Sources.Count != 1) throw new Exception("Generation undo");
        Console.WriteLine("GENERATION_IMPORT_OK");
    });

    private sealed class GenerationChat(string root) : HttpMessageHandler
    {
        private int round;
        public string? Video { get; private set; }

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            string text = await request.Content!.ReadAsStringAsync(token);
            if (text.Contains(root) || text.Contains("fake-key")) throw new Exception("Generation secrets leaked");
            var payload = JsonNode.Parse(text)!;
            var names = payload["tools"]!.AsArray().Select(t => (string?)t!["function"]!["name"]).ToArray();
            if (!names.Contains("generate_image") || !names.Contains("generate_video")) throw new Exception("Missing tools");
            var messages = payload["messages"]!.AsArray();
            string? previous = round == 0 ? null :
                (string?)JsonNode.Parse((string)messages[^1]!["content"]!)!["footage"];
            var reply = new JsonObject();
            if (round == 2)
            {
                Video = previous;
                reply["content"] = "Done";
            }
            else
            {
                var args = new JsonObject { ["prompt"] = "shot" };
                if (round == 1) { args["footage"] = previous; args["frame"] = 0; }
                reply["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = "call" + round, ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = round == 0 ? "generate_image" : "generate_video",
                        ["arguments"] = args.ToJsonString() }
                });
            }
            round++;
            var response = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = reply }) };
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK) { Content = new StringContent(response.ToJsonString()) };
        }
    }
}
