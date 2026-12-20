using Quercus;

namespace Oak.Application;

public sealed partial class ProjectDocument
{
    public void EditSource(Sequence seq, Footage item, ulong? video, ulong? audio, long start, long length,
        long offset, bool insert)
    {
        if (!Sources.Contains(item) || (video != null && item.Width <= 0) || (audio != null && !item.HasAudio) ||
            checked(offset + length) > FrameTime.Count(item.Width > 0 ?
                FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate))
            throw new InvalidOperationException("Invalid source selection");
        Change(() => session.EditSource(seq.Id, item.Id, video, audio, start, length, offset, insert));
    }

    public void PlaceMedia(Sequence seq, ulong destination, long start,
        IReadOnlyList<(Footage Item, long Offset, long Length)> items)
    {
        if (start < 0 || items.Count == 0) throw new ArgumentOutOfRangeException(nameof(start));
        var tracks = Tracks(seq.Id);
        var target = tracks.Single(t => t.Id == destination);
        if (target.Media == TrackMedia.Subtitle || target.Locked)
            throw new InvalidOperationException("Choose an unlocked audio or video track");
        var sources = Sources.ToDictionary(s => s.Id);
        var edits = new List<Action>();
        foreach (var (item, offset, length) in items)
        {
            if (!sources.TryGetValue(item.Id, out var live) || live != item || length <= 0 || offset < 0 ||
                checked(offset + length) > FrameTime.Count(item.Width > 0 ?
                    FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate))
                throw new InvalidOperationException("Invalid media range");
            long first = start, end = checked(start + length);
            nuint Lane(TrackMedia media)
            {
                var lane = tracks.FirstOrDefault(t => t.Media == media && t.Index == target.Index)
                    ?? tracks.FirstOrDefault(t => t.Media == media && t.Index == 0);
                if (lane == null || lane.Locked) throw new InvalidOperationException("Missing or locked track");
                if (lane.Blocks.Any(b => (Int128)b.Start.Numerator * seq.FrameRate.Numerator <
                    (Int128)end * seq.FrameRate.Denominator * b.Start.Denominator &&
                    (Int128)b.End.Numerator * seq.FrameRate.Numerator >
                    (Int128)first * seq.FrameRate.Denominator * b.End.Denominator))
                    throw new InvalidOperationException("Drop would overwrite an existing clip");
                return (nuint)lane.Index;
            }
            var video = item.Width > 0 ? Lane(TrackMedia.Video) : 0;
            var audio = item.HasAudio ? Lane(TrackMedia.Audio) : 0;
            if (item.Width > 0 && item.HasAudio)
                edits.Add(() => session.PlaceLinked(item.Id, first, end, offset, video, audio));
            else if (item.HasAudio)
                edits.Add(() => session.PlaceAudio(item.Id, audio, first, end, offset));
            else if (item.Width > 0)
                edits.Add(() => session.PlaceVideo(item.Id, video, first, end, offset));
            else throw new InvalidOperationException("Unsupported media");
            start = end;
        }
        session.SelectSequence(seq.Id);
        Change(() =>
        {
            session.BeginEditGroup("Place media");
            try { foreach (var edit in edits) edit(); }
            catch { session.FinishEditGroup(false); throw; }
            session.FinishEditGroup(true);
        });
    }
}
