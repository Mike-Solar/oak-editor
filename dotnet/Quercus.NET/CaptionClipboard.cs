using System.Text.Json.Nodes;

namespace Quercus;

public sealed partial class Captions
{
    /// <summary>Copy a cue from another caption snapshot, retaining its duration,
    /// effective style, word timing, and metadata with a fresh identity.</summary>
    public Captions PasteCue(Captions source, Guid cueId, int targetTrack, long start)
    {
        ArgumentNullException.ThrowIfNull(source);
        for (int t = 0; t < source.Tracks.Count; ++t)
        {
            var track = source.Tracks[t];
            for (int i = 0; i < track.Cues.Count; ++i)
            {
                if (track.Cues[i].Id != cueId) continue;
                var sourceTrack = source.root["tracks"]![t]!;
                var sourceCue = sourceTrack["cues"]![i]!;
                var cue = sourceCue.DeepClone();
                cue["id"] = Guid.NewGuid().ToString();
                // Preserve the effective font and effects across differently styled tracks.
                if (sourceCue["style"] == null &&
                    targetTrack >= 0 && targetTrack < Tracks.Count &&
                    !JsonNode.DeepEquals(sourceTrack["style"], root["tracks"]![targetTrack]!["style"]))
                    cue["style"] = sourceTrack["style"]?.DeepClone();
                long duration = track.Cues[i].End - track.Cues[i].Start;
                return OverwriteRange(root.DeepClone(), targetTrack, start, unchecked(start + duration), cue);
            }
        }
        throw new ArgumentException("Missing caption", nameof(cueId));
    }
}
