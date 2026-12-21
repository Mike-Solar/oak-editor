using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Copy a cue from another caption snapshot, retaining its duration,
    /// effective style, word timing, and metadata with a fresh identity.</summary>
    public Captions PasteCue(Captions source, Guid cueId, int targetTrack, long start)
        => PasteCues(source, [(cueId, targetTrack, start)]);

    // Read all source cues from the original snapshot even for an overlapping
    // paste on the same track. Clone and validate the destination only once.
    public Captions PasteCues(Captions source, IEnumerable<(Guid Id, int Track, long Start)> placements)
        => PlaceCues(source, placements, false);

    public Captions MoveCues(IReadOnlySet<Guid> ids, long shift, int trackOffset)
    {
        var placements = Tracks.SelectMany((track, i) => track.Cues.Where(c => ids.Contains(c.Id))
            .Select(c => (c.Id, i + trackOffset, checked(c.Start + shift))));
        return RemoveCues(ids).PlaceCues(this, placements, true);
    }

    private Captions PlaceCues(Captions source, IEnumerable<(Guid Id, int Track, long Start)> placements, bool move)
    {
        ArgumentNullException.ThrowIfNull(source);
        var pending = placements.ToDictionary(p => p.Id);
        var copy = root.DeepClone();
        for (int t = 0; t < source.Tracks.Count; ++t)
        {
            var track = source.Tracks[t];
            for (int i = 0; i < track.Cues.Count; ++i)
            {
                if (!pending.Remove(track.Cues[i].Id, out var placement)) continue;
                var (_, targetTrack, start) = placement;
                var sourceTrack = source.root["tracks"]![t]!;
                var sourceCue = sourceTrack["cues"]![i]!;
                var cue = sourceCue.DeepClone();
                if (!move) cue["id"] = Guid.NewGuid().ToString();
                // Preserve the effective font and effects across differently styled tracks.
                if (sourceCue["style"] == null &&
                    targetTrack >= 0 && targetTrack < Tracks.Count &&
                    !JsonNode.DeepEquals(sourceTrack["style"], root["tracks"]![targetTrack]!["style"]))
                    cue["style"] = sourceTrack["style"]?.DeepClone();
                long duration = track.Cues[i].End - track.Cues[i].Start;
                ApplyOverwrite(copy, targetTrack, start, unchecked(start + duration), cue);
            }
        }
        if (pending.Count != 0) throw new ArgumentException("Missing caption", nameof(placements));
        return new(copy);
    }
}
