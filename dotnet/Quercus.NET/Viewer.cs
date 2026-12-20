namespace Quercus;

public readonly record struct Footage(ulong Id, string Path, int Width, int Height, Rational Rate, Rational Length, bool HasAudio);
public sealed record DisplayFrame(int Width, int Height, bool IsPq, ReadOnlyMemory<float> Pixels);

public sealed unsafe partial class EditorSession
{
    public IReadOnlyList<Footage> MediaItems()
    {
        CheckAccess();
        var result = new List<Footage>();
        foreach (var id in BinItems())
        {
            if (Native.footage_filename(project, id, null, 0) <= 0) continue;
            StreamVideoParams video = default;
            bool hasVideo = Native.footage_video_params(project, id, 0, &video) != 0;
            result.Add(new(id, FootagePath(id), video.width, video.height, video.frame_rate,
                hasVideo ? Native.footage_video_stream_length(project, id, 0) : Native.footage_duration(project, id),
                Native.footage_audio_stream_count(project, id) > 0));
        }
        return result;
    }

    public Rational SequenceLength(ulong id)
    {
        CheckAccess();
        return Native.sequence_length(project, id);
    }

    private byte[] ColorSetting(ReadOnlySpan<byte> key, ReadOnlySpan<byte> fallback)
    {
        Span<byte> text = stackalloc byte[128];
        fixed (byte* name = key, buffer = text)
        {
            int size = Native.project_setting(project, name, (nuint)key.Length, buffer, (nuint)text.Length);
            if (size >= text.Length) throw new InvalidDataException("Invalid color setting");
            return size <= 0 ? fallback.ToArray() : text[..size].ToArray();
        }
    }

    /// <summary>Render an independent, tightly packed display frame. The process
    /// supports a single active project color pipeline. A running native render
    /// retains the project, and cancellation suppresses delivery of its result.</summary>
    public Task<DisplayFrame> RenderAsync(ulong viewer, Rational time, int width, int height,
        CancellationToken cancel = default) => RenderAsync(viewer, null, time, width, height, cancel);

    /// <summary>Render into a tightly packed caller-owned buffer. The caller must
    /// give the worker exclusive access through completion, and must not reuse
    /// the buffer while any consumer retains the returned frame.</summary>
    public Task<DisplayFrame> RenderIntoAsync(ulong viewer, Rational time, int width, int height,
        float[] destination, CancellationToken cancel = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        if (width <= 0 || height <= 0 || (long)width * height != destination.LongLength / 4 ||
            destination.Length % 4 != 0) throw new ArgumentException("Invalid RGBA buffer", nameof(destination));
        return RenderAsync(viewer, null, time, width, height, cancel, destination: destination);
    }

    public Task<DisplayFrame> RenderAngleAsync(Multicam camera, Angle angle, Rational time,
        int width, int height, CancellationToken cancel = default, bool forcePq = false) =>
        RenderAsync(camera.SourceSequence, angle.Track, time, width, height, cancel, forcePq: forcePq);

    private Task<DisplayFrame> RenderAsync(ulong viewer, ulong? track, Rational time, int width, int height,
        CancellationToken cancel, bool thumbnail = false, bool forcePq = false, float[]? destination = null)
    {
        CheckAccess();
        if (Native.node_id_is_valid(viewer) == 0 || time.Denominator <= 0 || time.Numerator < 0)
            throw new ArgumentException("Invalid viewer or time");
        if (width <= 0 || height <= 0 || (long)width * height > Array.MaxLength / 16)
            throw new ArgumentOutOfRangeException(nameof(width));
        cancel.ThrowIfCancellationRequested();
        var working = "acescg"u8.ToArray();
        var gamut = ColorSetting("outputgamut"u8, "srgb"u8);
        var transfer = ColorSetting("outputtransfer"u8, "srgb"u8);
        var reference = new ProjectHandle(Native.editor_project(session));
        if (reference.IsInvalid) throw new InvalidOperationException("Cannot retain project");
        // Always enter the delegate so even a queued cancellation releases the reference.
        return Task.Run(() =>
        {
            using (reference)
            using (new OpenFxRender.Lease(cancel))
            lock (renderLock)
            {
                cancel.ThrowIfCancellationRequested();
                byte[] actual = new byte[32];
                fixed (byte* w = working, g = gamut, t = transfer, a = actual)
                {
                    if (Native.core_color_set_pipeline_settings(w, (nuint)working.Length,
                        g, (nuint)gamut.Length, t, (nuint)transfer.Length) == 0)
                        throw new InvalidDataException("Cannot set color pipeline");
                    int length = Native.core_color_get_working_space(a, (nuint)actual.Length);
                    if (length <= 0 || length >= actual.Length) throw new InvalidDataException("Missing color space");
                    if (!actual.AsSpan(0, length).SequenceEqual("acescg"u8))
                        throw new InvalidDataException("Unsupported working space");
                    bool pq = false;
                    // The native success contract initializes all RGBA components. Failed or
                    // cancelled frames never leave this method. Skip a full-frame zero fill.
                    var pixels = destination ?? GC.AllocateUninitializedArray<float>(checked(width * height * 4));
                    fixed (float* data = pixels)
                    {
                        var render = new OpenFxRender.Scope(OpenFxEnabled);
                        try
                        {
                            int signal = Native.render_preview_f32(reference, viewer, track ?? Native.node_id_invalid(),
                                time, width, height, forcePq ? (byte)1 : (byte)0, data, (nuint)pixels.Length);
                            if (signal is not (0 or 1)) throw new InvalidDataException("Render failed");
                            pq = signal == 1;
                        }
                        finally { render.Finish(); }
                        cancel.ThrowIfCancellationRequested();
                        if (thumbnail && pq)
                        {
                            MapThumbnail(pixels);
                            pq = false;
                        }
                    }
                    cancel.ThrowIfCancellationRequested();
                    return new DisplayFrame(width, height, pq, pixels);
                }
            }
        });
    }

    private static readonly object renderLock = new();
}
