namespace Quercus;

/// <summary>Horizontal, non-overwriting moves on the sequence frame grid.</summary>
public sealed class ClipMove
{
    public readonly record struct Span(ulong Id, ulong Track, long Start, long End, bool Locked, bool IsClip);
    private readonly Span[] all;
    private readonly Span[] moving;
    private readonly HashSet<ulong> ids;
    private readonly Dictionary<ulong, Span[]> occupied;
    private readonly Dictionary<ulong, ulong[]> links = [];
    private readonly long[] anchors;
    private readonly long[] edges;
    private readonly long min, max;
    private readonly EditorSession? owner;
    private readonly ulong sequence;
    internal ulong Sequence => sequence;
    private readonly Rational rate;
    private readonly (ulong Id, TrackMedia Media, int Index, bool Locked)[] layout;
    private static (ulong, TrackMedia, int, bool)[] Layout(IEnumerable<TimelineTrack> tracks) =>
        tracks.Select(t => (t.Id, t.Media, t.Index, t.Locked)).ToArray();
    public IReadOnlyList<Span> Moving { get; }

    internal ClipMove(ulong sequence, Rational rate, Span[] all, IEnumerable<ulong> selected, EditorSession? owner = null, IReadOnlyList<TimelineTrack>? tracks = null)
    {
        this.owner = owner;
        layout = Layout(tracks ?? []);
        this.sequence = sequence;
        this.rate = rate;
        this.all = all;
        ids = selected.ToHashSet();
        moving = all.Where(b => ids.Contains(b.Id)).ToArray();
        if (ids.Count == 0 || moving.Length != ids.Count || moving.Any(b => b.Locked || !b.IsClip))
            throw new InvalidOperationException("Missing or locked clip");
        foreach (var track in moving.GroupBy(b => b.Track))
        {
            long end = 0;
            foreach (var block in track.OrderBy(b => b.Start))
            {
                if (block.Start < end || block.End <= block.Start)
                    throw new InvalidOperationException("Overlapping or empty selection");
                end = block.End;
            }
        }
        Moving = Array.AsReadOnly(moving);
        if (owner != null)
            foreach (var block in moving) links[block.Id] = owner.LinkedBlocks(block.Id).Order().ToArray();
        var stationary = all.Where(b => !ids.Contains(b.Id)).ToArray();
        occupied = stationary.GroupBy(b => b.Track).ToDictionary(g => g.Key, g => g.OrderBy(b => b.Start).ToArray());
        anchors = stationary.SelectMany(b => new[] { b.Start, b.End }).Append(0).Distinct().Order().ToArray();
        edges = moving.SelectMany(b => new[] { b.Start, b.End }).Distinct().ToArray();
        min = -moving.Min(b => b.Start);
        max = long.MaxValue / rate.Denominator - moving.Max(b => b.End);
    }

    private static long Grid(Rational point, Rational rate)
    {
        Int128 n = (Int128)point.Numerator * rate.Numerator;
        Int128 d = (Int128)point.Denominator * rate.Denominator;
        if (n < 0 || d <= 0 || n % d != 0) throw new InvalidOperationException("Off-grid clip");
        return checked((long)(n / d));
    }

    internal static Span[] Spans(IReadOnlyList<TimelineTrack> tracks, Rational rate) =>
        tracks.Where(t => t.Media != TrackMedia.Subtitle).SelectMany(t => t.Blocks.Select(b =>
            new Span(b.Id, t.Id, Grid(b.Start, rate), Grid(b.End, rate), t.Locked, b.IsClip))).ToArray();

    public long? Preview(long requested, long playhead, long tolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        ArgumentOutOfRangeException.ThrowIfNegative(playhead);
        if (requested == 0) return 0;
        long delta = Math.Max(min, requested);
        if (delta > max) return null;
        bool Clear(long shift)
        {
            foreach (var b in moving)
            {
                if (!occupied.TryGetValue(b.Track, out var blocks)) continue;
                foreach (var other in blocks)
                {
                    if (other.Start >= b.End + shift) break;
                    if (other.End > b.Start + shift) return false;
                }
            }
            return true;
        }
        if (tolerance > 0)
        {
            var options = new HashSet<long>();
            foreach (long edge in edges)
            {
                long position = edge + delta;
                long from = position - tolerance;
                int i = Array.BinarySearch(anchors, from);
                if (i < 0) i = ~i;
                for (; i < anchors.Length && anchors[i] - position <= tolerance; i++)
                    options.Add(anchors[i] - edge);
                if (Math.Abs(playhead - position) <= tolerance) options.Add(playhead - edge);
            }
            foreach (long shift in options.Where(s => s >= min && s <= max)
                         .OrderBy(s => Int128.Abs((Int128)s - delta)).ThenBy(s => s))
                if (Clear(shift)) return shift;
        }
        return Clear(delta) ? delta : null;
    }

    internal void Validate(EditorSession session)
    {
        if (owner != session) throw new InvalidOperationException("Different project");
        var latest = session.VideoSequences().Single(s => s.Id == sequence);
        var tracks = session.Tracks(sequence);
        if (!latest.FrameRate.Equals(rate) || !Layout(tracks).SequenceEqual(layout) ||
            !Spans(tracks, rate).SequenceEqual(all) ||
            links.Any(p => !session.LinkedBlocks(p.Key).Order().SequenceEqual(p.Value)))
            throw new InvalidOperationException("Timeline changed or occupied");
    }

    public void Apply(EditorSession session, long delta)
    {
        if (delta == 0) return;
        Validate(session);
        if (Preview(delta, 0, 0) != delta) throw new InvalidOperationException("Destination occupied");
        session.CommitMove(moving[0], moving.Skip(1).Select(b => b.Id).ToArray(), delta);
    }
}

public sealed unsafe partial class EditorSession
{
    public ClipMove PlanMove(ulong sequence, IEnumerable<ulong> selected)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var tracks = Tracks(sequence);
        var ids = ResolveSelection(tracks, selected, LinkedBlocks);
        return new(sequence, rate, ClipMove.Spans(tracks, rate), ids, this, tracks);
    }

    public ulong[] LinkedSelection(ulong sequence, IEnumerable<ulong> selected) =>
        ResolveSelection(Tracks(sequence), selected, LinkedBlocks);

    internal static ulong[] ResolveSelection(IReadOnlyList<TimelineTrack> tracks, IEnumerable<ulong> selected,
        Func<ulong, IReadOnlyList<ulong>> links)
    {
        var available = tracks.Where(t => !t.Locked && t.Media != TrackMedia.Subtitle)
            .SelectMany(t => t.Blocks).Where(b => b.IsClip).Select(b => b.Id).ToHashSet();
        var ids = selected.ToHashSet();
        if (ids.Count == 0) throw new InvalidOperationException("Empty selection");
        var pending = new Queue<ulong>(ids);
        while (pending.TryDequeue(out var id))
        {
            if (!available.Contains(id)) throw new InvalidOperationException("Missing or locked clip");
            foreach (var linked in links(id))
                if (ids.Add(linked)) pending.Enqueue(linked);
        }
        return ids.ToArray();
    }

    internal void CommitMove(ClipMove.Span first, ulong[] others, long delta)
    {
        fixed (ulong* ids = others)
            RunEdit(EditOperation.MoveClipWithLinks, new()
            {
                a = first.Id, b = first.Track, new_frame = checked(first.Start + delta),
                ids = (nint)ids, ids_len = (nuint)others.Length
            }, "");
    }
}

public sealed partial class EditorSession
{
    /// <summary>Lift selected clips and linked partners without moving later clips.</summary>
    public void DeleteClips(ulong sequence, IEnumerable<ulong> selected)
    {
        CommitDelete(LinkedSelection(sequence, selected));
    }

    internal void CommitDelete(IEnumerable<ulong> ids)
    {
        BeginEditGroup("Delete linked clips");
        try
        {
            foreach (ulong id in ids)
                RunEdit(EditOperation.DeleteClip, new() { a = id }, "");
        }
        catch
        {
            FinishEditGroup(false);
            throw;
        }
        FinishEditGroup(true);
    }
}
