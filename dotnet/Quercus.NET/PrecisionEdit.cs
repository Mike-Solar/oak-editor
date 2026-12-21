namespace Quercus;

/// <summary>The four tools share one frame delta across linked video and audio.</summary>
public enum PrecisionTool { Ripple, Roll, Slip, Slide }

public sealed unsafe partial class EditorSession
{
    /// <summary>
    /// Resolve neighbours before opening history. Native edits operate on one
    /// track at a time, so a failed follower must undo the whole gesture.
    /// </summary>
    public void PrecisionEdit(ulong sequence, ulong clip, PrecisionTool tool, bool head, long delta)
    {
        if (delta == 0) return;
        var selection = PlanMove(sequence, [clip]);
        CommitPrecision(sequence, tool, head, [(selection, delta)]);
    }

    public void PrecisionAt(ulong sequence, ulong[] clips, bool roll, bool head, long frame)
    {
        var done = new HashSet<ulong>();
        var groups = new List<(ClipMove, long)>();
        var tracks = Tracks(sequence);
        var unlocked = tracks.Where(t => !t.Locked).SelectMany(t => t.Blocks).Select(b => b.Id).ToHashSet();
        foreach (var id in clips)
        {
            if (done.Contains(id) || !unlocked.Contains(id)) continue;
            var plan = PlanMove(sequence, [id]);
            var anchor = plan.Moving.Single(b => b.Id == id);
            if (!roll && (frame <= anchor.Start || frame >= anchor.End)) continue;
            long delta = checked(frame - (head ? anchor.Start : anchor.End));
            if (delta == 0) continue;
            if (plan.Moving.Any(b => (head ? b.Start : b.End) != (head ? anchor.Start : anchor.End)))
                throw new InvalidOperationException("Linked edges do not align");
            done.UnionWith(plan.Moving.Select(b => b.Id));
            groups.Add((plan, delta));
        }
        if (groups.Count != 0)
            CommitPrecision(sequence, roll ? PrecisionTool.Roll : PrecisionTool.Ripple, head, groups);
    }

    private void CommitPrecision(ulong sequence, PrecisionTool tool, bool head,
        IReadOnlyList<(ClipMove Plan, long Delta)> groups)
    {
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var tracks = Tracks(sequence);
        var spans = ClipMove.Spans(tracks, rate);
        var commands = new List<Action>();
        void Require(bool ok)
        {
            if (!ok) throw new InvalidOperationException("Edit exceeds the source or an adjacent clip");
        }
        long Offset(ClipMove.Span b)
        {
            Require(b.IsClip && !b.Locked && Native.block_speed(project, b.Id) == 1 &&
                Native.block_reversed(project, b.Id) == 0);
            var source = Native.block_footage(project, b.Id);
            if (Native.node_id_is_valid(source) != 0 && StillSource(source)) return 0;
            var offset = Native.block_media_in(project, b.Id);
            long frame = SourceFrames(offset, rate);
            Require((Int128)frame * rate.Denominator * offset.Denominator ==
                (Int128)offset.Numerator * rate.Numerator);
            return frame;
        }
        void Check(ClipMove.Span b, long start, long end, long offset)
        {
            Require(start >= 0 && end > start && end <= long.MaxValue / rate.Denominator);
            var source = Native.block_footage(project, b.Id);
            if (Native.node_id_is_valid(source) == 0)
            {
                Require(tool != PrecisionTool.Slip && Title(Graph(sequence, b.Id)) != null);
                return;
            }
            if (StillSource(source)) return;
            Require(offset >= 0);
            var duration = tracks.Single(t => t.Id == b.Track).Media == TrackMedia.Video
                ? Native.footage_video_stream_length(project, source, 0) : Native.footage_duration(project, source);
            Require(checked(offset + (end - start)) <= SourceFrames(duration, rate, new Rational(0, 1)));
        }
        var affected = new HashSet<ulong>();
        // Two mutations on one lane would invalidate precomputed neighbours.
        var editedTracks = new HashSet<ulong>();
        foreach (var (selection, delta) in groups)
        foreach (var b in selection.Moving)
        {
            Require(editedTracks.Add(b.Track));
            long offset = Offset(b);
            var row = spans.Where(s => s.Track == b.Track).OrderBy(s => s.Start).ToArray();
            int index = Array.FindIndex(row, s => s.Id == b.Id);
            affected.Add(b.Id);
            checked
            {
                if (tool == PrecisionTool.Slip)
                {
                    long media = offset + delta;
                    Check(b, b.Start, b.End, media);
                    commands.Add(() => RunEdit(EditOperation.SlipClip, new() { a = b.Id, new_frame = media }, ""));
                    continue;
                }
                if (tool == PrecisionTool.Ripple)
                {
                    // Keep the cut's timeline start fixed when removing the
                    // head. Slip the source and ripple the tail in one group.
                    long end = head ? b.End - delta : b.End + delta;
                    long media = head ? offset + delta : offset;
                    Check(b, b.Start, end, media);
                    foreach (var after in row.Skip(index + 1))
                    {
                        Require(after.IsClip && after.End + (end - b.End) <= long.MaxValue / rate.Denominator);
                        affected.Add(after.Id);
                    }
                    if (head) commands.Add(() => RunEdit(EditOperation.SlipClip, new() { a = b.Id, new_frame = media }, ""));
                    commands.Add(() => RunEdit(EditOperation.RippleTrimClip, new() { a = b.Id, new_frame = end }, ""));
                    continue;
                }
                if (tool == PrecisionTool.Roll)
                {
                    Require(head ? index > 0 : index + 1 < row.Length);
                    var left = head ? row[index - 1] : b;
                    var right = head ? b : row[index + 1];
                    Require(left.End == right.Start);
                    long cut = left.End + delta;
                    Check(left, left.Start, cut, Offset(left));
                    Check(right, cut, right.End, Offset(right) + delta);
                    affected.Add(left.Id);
                    affected.Add(right.Id);
                    commands.Add(() => RunEdit(EditOperation.RollEdit,
                        new() { a = b.Track, b = left.Id, c = right.Id, new_frame = cut }, ""));
                    continue;
                }
                Require(tool == PrecisionTool.Slide);
                long start = b.Start + delta;
                Check(b, start, b.End + delta, offset);
                if (index > 0)
                {
                    var left = row[index - 1];
                    Require(left.End == b.Start);
                    Check(left, left.Start, start, Offset(left));
                    affected.Add(left.Id);
                }
                if (index + 1 < row.Length)
                {
                    var right = row[index + 1];
                    Require(right.Start == b.End);
                    Check(right, b.End + delta, right.End, Offset(right) + delta);
                    affected.Add(right.Id);
                }
                commands.Add(() => RunEdit(EditOperation.SlideClip, new() { a = b.Id, new_frame = start }, ""));
            }
        }
        Require(affected.All(id => LinkedBlocks(id).All(affected.Contains)));
        ActivateSequence(sequence);
        BeginEditGroup(tool.ToString());
        try { foreach (var edit in commands) edit(); }
        catch { FinishEditGroup(false); throw; }
        FinishEditGroup(true);
    }
}
