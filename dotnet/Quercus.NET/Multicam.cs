namespace Quercus;

public sealed record Angle(ulong Track, string Name);
public sealed record Multicam(ulong Clip, ulong Node, ulong SourceSequence, int Current,
    int Rows, int Columns, IReadOnlyList<Angle> Angles);

public sealed unsafe partial class EditorSession
{
    public Multicam? CameraAt(ulong sequence, Rational time)
    {
        CheckAccess();
        if (time.Denominator <= 0 || time.Numerator < 0) throw new ArgumentException("Invalid time");
        ulong clip = Native.editor_multicam_clip_at(session, sequence, time);
        RawMulticamState state;
        if (Native.editor_multicam_state(session, clip, &state) == 0) return null;
        int rows, columns;
        if (state.source_count <= 0 || Native.editor_multicam_grid(state.source_count, &rows, &columns) == 0 ||
            rows <= 0 || columns <= 0 || (long)rows * columns < state.source_count)
            throw new InvalidDataException("Invalid camera grid");
        var angles = new List<Angle>();
        for (int i = 0; i < state.source_count; i++)
        {
            ulong track = Native.editor_multicam_source_track(session, state.multicam, i);
            if (Native.node_id_is_valid(track) == 0) throw new InvalidDataException("Missing camera track");
            int size = Native.editor_multicam_source_name(session, state.multicam, i, null, 0);
            byte[] text = new byte[checked(Math.Max(0, size) + 1)];
            fixed (byte* data = text)
                if (size > 0 && Native.editor_multicam_source_name(session, state.multicam, i, data, (nuint)text.Length) != size)
                    throw new InvalidDataException("Camera label changed");
            angles.Add(new(track, size > 0 ? Utf8.GetString(text, 0, size) : (i + 1).ToString()));
        }
        return new(clip, state.multicam, state.sequence, state.current_source, rows, columns, angles);
    }

    public ulong CreateMulticam(ulong host, ReadOnlySpan<ulong> footage, string name)
    {
        CheckAccess();
        if (footage.Length < 2) throw new ArgumentException("Select at least two angles");
        if (SequenceLength(host).Numerator != 0 || Tracks(host).Any(t => t.Blocks.Count != 0))
            throw new InvalidOperationException("Multicam requires an empty sequence");
        var available = MediaItems().Where(f => f.Width > 0).Select(f => f.Id).ToHashSet();
        foreach (ulong id in footage)
            if (!available.Remove(id)) throw new ArgumentException("Expected distinct video sources");
        double[] offsets = new double[footage.Length];
        ulong clip;
        fixed (ulong* ids = footage)
        fixed (double* values = offsets)
        {
            var result = RunEdit(EditOperation.CreateMulticamSequence, new()
            {
                a = host, ids = (nint)ids, ids_len = (nuint)footage.Length,
                values = (nint)values, values_len = (nuint)offsets.Length,
                result_ids = (nint)(&clip), result_ids_capacity = 1
            }, name);
            if (result.ids_len != 1 || Native.node_id_is_valid(clip) == 0)
                throw new InvalidDataException("Missing camera clip");
            return clip;
        }
    }

    public void SwitchAngle(ulong sequence, Rational time, int index, bool cut)
    {
        var camera = CameraAt(sequence, time) ?? throw new InvalidOperationException("Missing camera clip");
        if ((uint)index >= camera.Angles.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (camera.Current == index) return;
        RunEdit(EditOperation.SwitchMulticam, new()
        {
            a = camera.Clip, kind = index, enabled = cut ? (byte)1 : (byte)0, rate = time
        }, "");
    }

    private static void RenderTrack(ProjectHandle project, ulong viewer, ulong track, Rational time,
        int width, int height, float* data, CancellationToken cancel)
    {
        ulong task = Native.task_video_render_track(project, viewer, track, time, width, height, 0);
        if (task == 0) throw new InvalidDataException("Cannot render camera track");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            bool success = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!success) throw new InvalidDataException("Camera render failed");
            nint frame = Native.task_take_video(task);
            if (frame == 0) throw new InvalidDataException("No camera frame");
            try
            {
                VideoFrameInfo info;
                if (Native.video_buffer_info(frame, &info) == 0)
                    throw new InvalidDataException("Missing camera descriptor");
                nuint bytes = BufferShape.Camera(info, width, height);
                if (Native.video_buffer_copy_bytes(frame, (byte*)data, bytes) != bytes)
                    throw new InvalidDataException("Short camera buffer");
            }
            finally { Native.video_buffer_release(frame); }
        }
        finally { Native.task_release(task); }
    }
}
