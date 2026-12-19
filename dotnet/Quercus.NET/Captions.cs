using System.Text.Json.Nodes;

namespace Quercus;

public sealed record CaptionCue(Guid Id, long Start, long End, string Text);
public sealed record CaptionTrack(Guid Id, string Name, string Language, bool Visible, bool Locked,
    int Anchor, IReadOnlyList<CaptionCue> Cues);

/// <summary>Immutable snapshot of captions_v1. Edits retain native styling, metadata,
/// and per-cue overrides. Times are sequence frames with an exclusive end.</summary>
public sealed class Captions
{
    private readonly JsonNode root;
    public IReadOnlyList<CaptionTrack> Tracks { get; }
    internal byte[] Encode() => System.Text.Encoding.UTF8.GetBytes(root.ToJsonString());
    internal static Captions Decode(ReadOnlySpan<byte> bytes) =>
        new(JsonNode.Parse(bytes) ?? throw new InvalidDataException("Empty caption document"));

    private Captions(JsonNode root)
    {
        this.root = root;
        var tracks = new List<CaptionTrack>();
        foreach (var t in root["tracks"]!.AsArray())
        {
            var cues = new List<CaptionCue>();
            foreach (var c in t!["cues"]!.AsArray())
                cues.Add(new(Guid.Parse((string)c!["id"]!), (long)c["start"]!, (long)c["end"]!, (string)c["text"]!));
            tracks.Add(new(Guid.Parse((string)t["id"]!), (string)t["name"]!, (string)t["language"]!,
                (bool)t["visible"]!, (bool)t["locked"]!, (int)t["layout"]!["anchor"]!, cues.AsReadOnly()));
        }
        Tracks = tracks.AsReadOnly();
    }

    public Captions AddTrack(string name, string language = "und", int anchor = 7)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        ArgumentException.ThrowIfNullOrWhiteSpace(language);
        if (name.Contains('\0') || language.Split('-').Any(token =>
            token.Length is < 1 or > 8 || !token.All(char.IsAsciiLetterOrDigit)))
            throw new ArgumentException("Invalid caption track name or language");
        CheckAnchor(anchor);
        var copy = root.DeepClone();
        copy["tracks"]!.AsArray().Add((JsonNode)new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["name"] = name, ["language"] = language,
            ["visible"] = true, ["locked"] = false, ["style"] = new JsonObject(), ["cues"] = new JsonArray(),
            ["layout"] = new JsonObject
            {
                ["anchor"] = anchor, ["align"] = 1, ["x"] = 0, ["y"] = 0, ["width"] = .9,
                ["margin_x"] = .05, ["margin_y"] = .05
            }
        });
        return new(copy);
    }

    private static void CheckAnchor(int anchor)
    {
        if ((uint)anchor > 8) throw new ArgumentOutOfRangeException(nameof(anchor));
    }

    public Captions Configure(int index, bool visible, bool locked, int anchor)
    {
        CheckAnchor(anchor);
        var current = Tracks[index];
        if (current.Locked && current.Anchor != anchor) throw new InvalidOperationException("Track locked");
        var copy = root.DeepClone();
        var track = copy["tracks"]![index]!;
        track["visible"] = visible;
        track["locked"] = locked;
        track["layout"]!["anchor"] = anchor;
        return new(copy);
    }

    public Captions Insert(int index, long start, long end, string text)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(text);
        if (text.Contains('\0')) throw new ArgumentException("Invalid caption text");
        if (start < 0 || end <= start || end > int.MaxValue) throw new ArgumentException("Invalid caption range");
        var track = Tracks[index];
        if (track.Locked) throw new InvalidOperationException("Track locked");
        int i = 0;
        while (i < track.Cues.Count && track.Cues[i].End <= start) i++;
        if (i < track.Cues.Count && track.Cues[i].Start < end)
            throw new InvalidOperationException("Overlapping captions on the same track");
        var copy = root.DeepClone();
        copy["tracks"]![index]!["cues"]!.AsArray().Insert(i, new JsonObject
        {
            ["id"] = Guid.NewGuid().ToString(), ["start"] = start, ["end"] = end, ["text"] = text
        });
        return new(copy);
    }
}

public sealed unsafe partial class EditorSession
{
    public Captions ReadCaptions(ulong sequence)
    {
        CheckAccess();
        int length = Native.editor_captions_v1(session, sequence, null, 0);
        if (length <= 0) throw new InvalidDataException("Cannot read caption tracks");
        byte[] data = new byte[checked(length + 1)];
        fixed (byte* p = data)
            if (Native.editor_captions_v1(session, sequence, p, (nuint)data.Length) != length)
                throw new InvalidDataException("Captions changed during read");
        return Captions.Decode(data.AsSpan(0, length));
    }

    public void ReplaceCaptions(ulong sequence, Captions before, Captions after)
    {
        CheckAccess();
        var old = before.Encode();
        var next = after.Encode();
        fixed (byte* a = old, b = next)
            if (Native.editor_replace_captions_v1(session, sequence, a, (nuint)old.Length, b, (nuint)next.Length) == 0)
                throw new InvalidOperationException("Invalid or stale captions");
    }
}
