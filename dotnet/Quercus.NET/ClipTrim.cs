using System.Numerics;

namespace Quercus;

/// <summary>Trim a common edge of a linked group, keeping the opposite edge fixed.</summary>
public sealed class ClipTrim
{
    private readonly ClipMove group;
    private readonly long[] targets;
    private readonly List<(ulong Id, TransitionInfo Info)> movingEdges = [];
    public bool Head { get; }
    public long Earliest { get; }
    public long Latest { get; }
    public long Original { get; }
    public IReadOnlyList<ClipMove.Span> Moving => group.Moving;

    internal ClipTrim(ClipMove group, ClipMove.Span[] all, bool head, long available)
    {
        this.group = group;
        Head = head;
        ArgumentOutOfRangeException.ThrowIfNegative(available);
        var first = Moving[0];
        Original = head ? first.Start : first.End;
        var ids = Moving.Select(b => b.Id).ToHashSet();
        var fixedClips = all.Where(b => !ids.Contains(b.Id)).ToArray();
        targets = fixedClips.SelectMany(b => new[] { b.Start, b.End }).Append(0).Distinct().ToArray();
        Earliest = head ? Original - Math.Min(Original, available) : 0;
        Latest = head ? long.MaxValue : Original + Math.Min(long.MaxValue - Original, available);
        foreach (var block in Moving)
        {
            if ((head ? block.Start : block.End) != Original)
                throw new InvalidOperationException("Linked edges do not align");
            if (head) Latest = Math.Min(Latest, block.End - 1);
            else Earliest = Math.Max(Earliest, block.Start + 1);
            long fixedLimit = head ? block.End : block.Start;
            long fadeLength = 0;
            foreach (var other in fixedClips.Where(b => b.Track == block.Track))
            {
                // A transition overlays its own inputs. The fixed end must still
                // cover its wedge. A single-sided fade travels with the dragged edge.
                if (other.Transition is { } t && (t.Next == block.Id || t.Previous == block.Id))
                {
                    if (head == (t.Next == block.Id))
                    {
                        movingEdges.Add((other.Id, t));
                        if (t.Next == 0 || t.Previous == 0)
                            fadeLength = other.End - other.Start;
                    }
                    else fixedLimit = head ? Math.Min(fixedLimit, other.Start) : Math.Max(fixedLimit, other.End);
                    continue;
                }
                if (other.Start < block.End && other.End > block.Start)
                    throw new InvalidOperationException("Overlapping clip");
                if (head && other.End <= Original) Earliest = Math.Max(Earliest, other.End);
                if (!head && other.Start >= Original) Latest = Math.Min(Latest, other.Start);
            }
            if (head) Latest = Math.Min(Latest, fixedLimit - fadeLength);
            else Earliest = Math.Max(Earliest, checked(fixedLimit + fadeLength));
            if (Earliest > Latest) throw new InvalidOperationException("Transition exceeds available frames");
        }
    }

    public long Preview(long frame, long playhead, long tolerance)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(tolerance);
        if (frame == Original) return Original;
        long edge = Math.Clamp(frame, Earliest, Latest);
        if (tolerance == 0) return edge;
        return targets.Append(playhead).Where(t => t >= Earliest && t <= Latest && Math.Abs(t - edge) <= tolerance)
            .OrderBy(t => Math.Abs(t - edge)).ThenBy(t => t).FirstOrDefault(edge);
    }

    public void Apply(EditorSession session, long frame)
    {
        if (frame == Original) return;
        group.Validate(session);
        var live = session.PlanTrim(group, Head);
        if (frame < live.Earliest || frame > live.Latest || frame < Earliest || frame > Latest)
            throw new InvalidOperationException("Trim exceeds source or adjacent clip");
        // Reject unrepresentable NTSC boundaries before starting any linked edit.
        group.ValidateTrim(Head, frame);
        session.CommitTrim(Moving, Head, frame, live.movingEdges);
    }
}

public sealed unsafe partial class EditorSession
{
    public ClipTrim PlanTrim(ulong sequence, ulong clip, bool head) =>
        PlanTrim(PlanMove(sequence, [clip]), head);

    internal ClipTrim PlanTrim(ClipMove group, bool head)
    {
        var seq = VideoSequences().Single(s => s.Id == group.Sequence);
        var tracks = Tracks(seq.Id);
        long available = long.MaxValue;
        foreach (var block in group.Moving)
        {
            if (tracks.Single(t => t.Id == block.Track).Blocks.Single(b => b.Id == block.Id).IsAdjustment)
            {
                // The adjusted composite has no finite source handles.
                available = Math.Min(available, head ? block.Start : int.MaxValue - block.End);
                continue;
            }
            if (Native.block_speed(project, block.Id) != 1 || Native.block_reversed(project, block.Id) != 0)
                throw new InvalidOperationException("Retimed clip");
            // The linked audio may start with silence or run past the end
            // of this angle. Both edges are bounded by the nested sequence.
            ulong host = block.Id;
            RawMulticamState camera;
            bool multicam = Native.editor_multicam_state(session, host, &camera) != 0;
            if (!multicam && tracks.Single(t => t.Id == block.Track).Media == TrackMedia.Audio)
            {
                foreach (var linked in LinkedBlocks(block.Id))
                    if (Native.editor_multicam_state(session, linked, &camera) != 0)
                    {
                        host = linked;
                        multicam = true;
                        break;
                    }
            }
            if (multicam)
            {
                var local = Native.block_media_in(project, host);
                long room = head ? SourceFrames(local, seq.FrameRate) :
                    SourceFrames(SequenceLength(camera.sequence), seq.FrameRate, local) - (block.End - block.Start);
                available = Math.Min(available, Math.Max(0, room));
                continue;
            }
            ulong footage = Native.block_footage(project, block.Id);
            if (Native.node_id_is_valid(footage) == 0)
            {
                var graph = Graph(seq.Id, block.Id);
                if (Title(graph) == null && !graph.Nodes.Any(n => graph.Chain.Contains(n.Id) &&
                    Enum.GetValues<VideoGenerator>().Any(g => GeneratorType(g) == n.Type)))
                    throw new InvalidOperationException("No source file");
                // A generated clip has no file duration or source preroll.
                available = Math.Min(available, head ? block.Start : int.MaxValue - block.End);
                continue;
            }
            if (tracks.Single(t => t.Id == block.Track).Media == TrackMedia.Video && StillSource(footage))
            {
                available = Math.Min(available, head ? block.Start : int.MaxValue - block.End);
                continue;
            }
            var offset = Native.block_media_in(project, block.Id);
            if (offset.Numerator < 0 || offset.Denominator <= 0)
                throw new InvalidOperationException("Invalid source offset");
            if (head) available = Math.Min(available, SourceFrames(offset, seq.FrameRate));
            else
            {
                bool video = tracks.Single(t => t.Id == block.Track).Media == TrackMedia.Video;
                var duration = video ? Native.footage_video_stream_length(project, footage, 0) :
                    Native.footage_duration(project, footage);
                long room = SourceFrames(duration, seq.FrameRate, offset);
                available = Math.Min(available, Math.Max(0, room - (block.End - block.Start)));
                available = Math.Min(available, long.MaxValue / seq.FrameRate.Denominator - block.End);
            }
        }
        return new(group, ClipMove.Spans(tracks, seq.FrameRate, group.Moving.Select(b => b.Id).ToHashSet()), head, available);
    }

    // Floor the preroll for head extension. For a tail, subtract the exact
    // source offset before counting the last partially covered frame.
    internal static long SourceFrames(Rational t, Rational rate, Rational? offset = null)
    {
        if (t.Numerator <= 0 || t.Denominator <= 0) return 0;
        BigInteger n = t.Numerator, d = t.Denominator;
        if (offset is { } start)
        {
            n = n * start.Denominator - d * start.Numerator;
            if (n <= 0) return 0;
            d *= start.Denominator;
        }
        n *= rate.Numerator;
        d *= rate.Denominator;
        return checked((long)((n + (offset.HasValue ? d - 1 : 0)) / d));
    }

    internal void CommitTrim(IReadOnlyList<ClipMove.Span> clips, bool head, long frame,
        IReadOnlyList<(ulong Id, TransitionInfo Info)> movingEdges)
    {
        ReadOnlySpan<byte> name = "Trim linked clips"u8;
        fixed (byte* p = name)
            if (Native.undo_group_begin(p, (nuint)name.Length) == 0)
                throw new InvalidOperationException("An undo group is already open");
        try
        {
            // Opening a gap breaks the shared seam. Detach it in the same
            // undo group so undo restores both clips and their original transition.
            foreach (var (id, info) in movingEdges)
                if (Native.block_edit_transition(project, id, info.Left, info.Right, -1) == 0)
                    throw new InvalidOperationException("Cannot detach transition");
            foreach (var block in clips)
                RunEdit(EditOperation.TrimClip, new()
                {
                    a = block.Id, in_ts = head ? frame : block.Start, out_ts = head ? block.End : frame
                }, "");
            foreach (var (_, info) in movingEdges)
            {
                if (info.Previous != 0 && info.Next != 0) continue;
                var fade = RunEdit(EditOperation.AddTransitionAtEdge, new()
                {
                    a = head ? info.Next : info.Previous, start_edge = head ? (byte)1 : (byte)0,
                    rate = head ? info.Right : info.Left
                }, "").primary;
                if (Native.block_edit_transition(project, fade, info.Left, info.Right, (int)info.Style) == 0)
                    throw new InvalidOperationException("Cannot relocate fade");
            }
        }
        catch
        {
            if (Native.undo_group_abort() == 0) throw new InvalidOperationException("Trim rollback failed");
            throw;
        }
        if (Native.undo_group_end() == 0) throw new InvalidOperationException("Trim history commit failed");
    }
}
