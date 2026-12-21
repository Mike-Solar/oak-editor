using System.Globalization;
using System.Text.Json.Nodes;
using Oak.Application;
using Quercus;

internal static class AutonomousChecks
{
    public static void RoughCut(string path)
    {
        var root = Directory.CreateTempSubdirectory("oak-rough-cut-");
        try
        {
            using var doc = new ProjectDocument(EditorSession.Create(), root.FullName);
            ulong id = doc.Create(new Sequence(0, "Rough cut", 64, 32, new Rational(30, 1)));
            var seq = doc.Sequences.Single();
            doc.Import(Path.GetFullPath(path));
            var tools = new AutonomousTools(doc, seq, true, true);
            string source = doc.Sources.Single().Id.ToString(CultureInfo.InvariantCulture);
            foreach (var kind in new[] { "audio", "video" })
                tools.Call("track_add", new() { ["kind"] = kind });
            tools.Call("clip_place_linked", new() { ["footage"] = source, ["start"] = 0, ["end"] = .8 });
            TimelineBlock[] Clips(TrackMedia kind) => doc.Tracks(id).Where(t => t.Media == kind)
                .SelectMany(t => t.Blocks).Where(b => b.IsClip).OrderBy(b => FrameTime.Count(b.Start, seq.FrameRate)).ToArray();
            string Clip(TrackMedia kind) => Clips(kind)[0].Id.ToString(CultureInfo.InvariantCulture);
            string video = Clip(TrackMedia.Video), audio = Clip(TrackMedia.Audio);
            tools.Call("audio_gain", new() { ["clip"] = audio, ["gain"] = .5 });
            tools.Call("audio_pan", new() { ["clip"] = audio, ["pan"] = .25 });
            tools.Call("audio_fades", new() { ["clip"] = audio, ["fade_in"] = .1, ["fade_out"] = .1 });
            var audioResult = tools.Call("audio_get", new() { ["clip"] = audio });
            if (audioResult["pan"]!.GetValue<double>() != .25 || audioResult["gain"]!.GetValue<double>() != .5)
                throw new Exception("Audio edits missing");
            string fx = tools.Call("effect_add", new() { ["clip"] = video,
                ["type_id"] = "org.olivevideoeditor.Olive.transform" })["effect"]!.GetValue<string>();
            tools.Call("effect_set_param", new() { ["clip"] = video, ["effect"] = fx, ["input"] = "pos_in", ["value"] = "4 2" });
            tools.Call("effect_keyframe", new() { ["clip"] = video, ["effect"] = fx, ["input"] = "pos_in",
                ["time"] = .2, ["value"] = "10 5" });
            var fields = tools.Call("effect_params", new() { ["clip"] = video, ["effect"] = fx })["params"]!.AsArray();
            if (fields.Single(f => f!["input"]!.GetValue<string>() == "pos_in")!["key_count"]!.GetValue<int>() == 0)
                throw new Exception("Missing assistant keyframe");
            tools.Call("effect_enable", new() { ["clip"] = video, ["effect"] = fx, ["enabled"] = false });
            tools.Call("effect_remove", new() { ["clip"] = video, ["effect"] = fx });
            if (tools.Call("effect_chain", new() { ["clip"] = video })["effects"]!.AsArray().Count != 0)
                throw new Exception("Assistant effect still present");
            tools.Call("clip_split", new() { ["clip"] = video, ["time"] = .4 });
            if (Clips(TrackMedia.Audio).Length != 2 || Clips(TrackMedia.Video).Length != 2)
                throw new Exception("Assistant lost partner");
            tools.Call("clip_delete", new() { ["clip"] = Clip(TrackMedia.Video), ["ripple"] = true });
            foreach (var kind in new[] { TrackMedia.Audio, TrackMedia.Video })
                if (Clips(kind).Single().Start.Numerator != 0) throw new Exception("Assistant ripple");
            var track = tools.Call("caption_track_add", new() { ["name"] = "Lyrics" })["track"]!.GetValue<string>();
            var cue = tools.Call("caption_add", new() { ["track"] = track, ["text"] = "Oak", ["start"] = 0, ["end"] = .2 })["cue"]!.GetValue<string>();
            tools.Call("caption_update", new() { ["track"] = track, ["cue"] = cue, ["text"] = "Oak!" });
            if (!tools.Call("captions_list", new()).ToJsonString().Contains("Oak!")) throw new Exception("Missing subtitle");
            tools.Call("caption_delete", new() { ["track"] = track, ["cue"] = cue });
            doc.Undo();
            if (doc.ReadCaptions(id).Tracks.Single().Cues.Single().Text != "Oak!") throw new Exception("Undo subtitle");
            Console.WriteLine("AUTONOMOUS_ROUGH_CUT_OK");
        }
        finally { root.Delete(true); }
    }

    public static void Run(string root)
    {
        using var document = new ProjectDocument(EditorSession.Create(), root);
        var id = document.Create(new Sequence(0, "Assistant", 640, 360, new Rational(30, 1)));
        var sequence = document.Sequences.Single();
        var tools = new AutonomousTools(document, sequence, false, false);
        var names = tools.OpenAITools().Select(t => t!["function"]!["name"]!.GetValue<string>()).ToArray();
        if (names.Any(n => n.StartsWith("effect_", StringComparison.Ordinal) || n.StartsWith("clip_place", StringComparison.Ordinal)
            || n == "media_list")) throw new Exception("Missing grant");
        int Lanes() => document.Tracks(id).Count(t => t.Media == TrackMedia.Video);
        TimelineBlock[] Clips() => document.Tracks(id).SelectMany(t => t.Blocks)
            .Where(b => b.IsClip).OrderBy(b => FrameTime.Count(b.Start, sequence.FrameRate)).ToArray();
        long Frames(Rational time) => FrameTime.Count(time, sequence.FrameRate);
        int lanes = Lanes();
        long before = EditHistory.Position;

        // Later calls must resolve IDs against the live sequence, including items
        // that did not exist when the assistant was constructed.
        tools.Call("track_add", new JsonObject { ["kind"] = "video" });
        if (Lanes() != lanes + 1) throw new Exception("Assistant track missing");
        tools.Call("title_add", new JsonObject { ["start"] = 0d, ["end"] = 2d, ["text"] = "Intro" });
        var title = Clips().Single();
        if (Frames(title.Start) != 0 || Frames(title.End) != 60 ||
            document.Title(document.Graph(id, title.Id))?.Text != "Intro")
            throw new Exception("Assistant title mismatch");
        string key = title.Id.ToString(CultureInfo.InvariantCulture);
        long revision = document.Revision;
        try
        {
            tools.Call("clip_split", new JsonObject { ["clip"] = key, ["time"] = -1d });
            throw new Exception("Assistant accepted an invalid cut");
        }
        catch (Exception e) when (e is InvalidDataException or InvalidOperationException or ArgumentException or System.Text.Json.JsonException) { }
        if (document.Revision != revision || EditHistory.Position != before + 2 || Clips().Length != 1)
            throw new Exception("Rejected cut mutated the project");

        tools.Call("clip_split", new JsonObject { ["clip"] = key, ["time"] = 1d });
        tools.Call("marker_add", new JsonObject { ["time"] = .5d, ["name"] = "Beat" });
        void CheckCut()
        {
            var clips = Clips();
            var marker = document.Markers(id).Single();
            if (clips.Length != 2 || Frames(clips[0].Start) != 0 || Frames(clips[0].End) != 30 ||
                Frames(clips[1].Start) != 30 || Frames(clips[1].End) != 60 ||
                marker.Label != "Beat" || Frames(marker.Time) != 15 || EditHistory.Position != before + 4)
                throw new Exception("Assistant cut, marker or history mismatch");
        }
        CheckCut();
        document.Undo();
        if (document.Markers(id).Count != 0 || Clips().Length != 2) throw new Exception("Undo marker");
        document.Undo();
        if (Frames(Clips().Single().End) != 60) throw new Exception("Undo cut");
        document.Undo();
        document.Undo();
        if (Lanes() != lanes || Clips().Length != 0 || EditHistory.Position != before)
            throw new Exception("Assistant undo changed existing tracks");
        for (int i = 0; i < 4; i++) document.Redo();
        CheckCut();
        // An external undo and redo invalidates the first prompt even at the same history index.
        try
        {
            tools.Call("track_add", new JsonObject { ["kind"] = "video" });
            throw new Exception("Stale assistant was allowed to edit");
        }
        catch (InvalidOperationException) { }
        CheckCut();
        var safe = new AutonomousTools(document, sequence, false, false);
        safe.Call("track_add", new() { ["kind"] = "audio" });
        safe.Call("undo", new());
        try
        {
            safe.Call("undo", new());
            throw new Exception("Overran undo boundary");
        }
        catch (InvalidOperationException) { }
        CheckCut();
        // Abort after the first confirmed write. No automatic retry or
        // rollback should change the remaining document or earlier history.
        using (var cancel = new CancellationTokenSource())
        {
            var partial = new AutonomousTools(document, sequence, false, false);
            partial.Edited += _ => cancel.Cancel();
            var mock = new Conversation(document.Tracks(sequence.Id).Count);
            using var service = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", mock);
            try
            {
                service.AskAsync("Add intro", true, false, document.AssistantRead, cancel.Token,
                    extended: true, autonomous: partial).GetAwaiter().GetResult();
                throw new Exception("Cancelled run completed");
            }
            catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
            if (partial.Applied != 1 || mock.Rounds != 1) throw new Exception("Unexpected edits after stop");
            document.Undo();
            CheckCut();
        }
        CheckChat(document, sequence);
        Console.WriteLine("AUTONOMOUS_EDIT_OK");
    }

    private static void CheckChat(ProjectDocument document, Sequence sequence)
    {
        var tools = new AutonomousTools(document, sequence, false, false);
        var mock = new Conversation(document.Tracks(sequence.Id).Count);
        using var service = new Assistant(k => k == "OAK_AI_BASE_URL" ? "https://example.invalid/v1" : "fixture", mock);
        var text = service.AskAsync("Add intro", true, false, document.AssistantRead, default,
            extended: true, autonomous: tools).GetAwaiter().GetResult();
        if (text != "Done" || mock.Rounds != 5 || tools.Applied != 3)
            throw new Exception("Incomplete autonomous conversation");
        var track = document.Tracks(sequence.Id).Single(t => t.Id.ToString(CultureInfo.InvariantCulture) == mock.Track);
        var title = track.Blocks.Single(b => b.IsClip);
        if (document.Title(document.Graph(sequence.Id, title.Id))?.Text != "Opening" ||
            !document.Markers(sequence.Id).Any(m => m.Label == "Start" && m.Time.Numerator == 0))
            throw new Exception("Conversation did not edit the live sequence");
    }

    // Keep the simulated replies synchronous on the native editor thread.
    private sealed class Conversation(int originalTracks) : HttpMessageHandler
    {
        public int Rounds { get; private set; }
        public string? Track { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            var payload = JsonNode.Parse(request.Content!.ReadAsStringAsync(token).GetAwaiter().GetResult())!;
            var messages = payload["messages"]!.AsArray();
            if (messages[0]!["role"]!.GetValue<string>() != "system" ||
                messages[1]!["content"]!.GetValue<string>() != "Add intro")
                throw new Exception("Missing autonomous instructions");
            JsonNode Previous() => JsonNode.Parse(messages[^1]!["content"]!.GetValue<string>())!;
            JsonObject Call(string name, JsonObject args) => new()
            {
                ["tool_calls"] = new JsonArray(new JsonObject
                {
                    ["id"] = $"call{Rounds}", ["type"] = "function",
                    ["function"] = new JsonObject { ["name"] = name, ["arguments"] = args.ToJsonString() }
                })
            };
            JsonObject message;
            switch (++Rounds)
            {
                case 1:
                    message = Call("track_add", new JsonObject { ["kind"] = "video" });
                    break;
                case 2:
                    Track = Previous()["track"]!.GetValue<string>();
                    message = Call("timeline_get", new JsonObject());
                    break;
                case 3:
                    var tracks = Previous()["sequences"]![0]!["tracks"]!.AsArray();
                    if (tracks.Count != originalTracks + 1 || !tracks.Any(t => t!["id"]!.GetValue<string>() == Track))
                        throw new Exception("Assistant read a stale timeline");
                    message = Call("title_add", new JsonObject
                    {
                        ["track"] = Track, ["text"] = "Opening", ["start"] = 0, ["end"] = 2
                    });
                    break;
                case 4:
                    message = Call("marker_add", new JsonObject { ["time"] = 0, ["name"] = "Start" });
                    break;
                case 5:
                    message = new JsonObject { ["content"] = "Done" };
                    break;
                default: throw new Exception("Unexpected assistant round");
            }
            var body = new JsonObject { ["choices"] = new JsonArray(new JsonObject { ["message"] = message }) };
            return Task.FromResult(new HttpResponseMessage { Content = new StringContent(body.ToJsonString()) });
        }
    }
}
