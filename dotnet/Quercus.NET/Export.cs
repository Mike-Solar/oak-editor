namespace Quercus;

public enum ExportPreset { H264, Wave }

public sealed unsafe partial class EditorSession
{
    private readonly ExportQueue exports = new();

    public Task ExportAsync(ulong id, string destination, ExportPreset preset, bool captions,
        IProgress<double>? progress = null, CancellationToken cancel = default)
    {
        CheckAccess();
        cancel.ThrowIfCancellationRequested();
        string path = Path.GetFullPath(destination);
        bool video = preset == ExportPreset.H264;
        if (!Enum.IsDefined(preset) || !Path.GetExtension(path).Equals(video ? ".mp4" : ".wav", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Invalid export extension");
        if (File.Exists(path) || Directory.Exists(path)) throw new IOException("Output already exists");
        var sequence = VideoSequences().Single(s => s.Id == id);
        var length = SequenceLength(id);
        if (length.Numerator <= 0 || length.Denominator <= 0) throw new InvalidOperationException("Empty sequence");
        if (video && ((sequence.Width | sequence.Height) & 1) != 0)
            throw new InvalidOperationException("H.264 requires even dimensions");
        var options = new EncodingParams
        {
            format = video ? 2 : 7, video_enabled = video ? (byte)1 : (byte)0,
            video_codec = 1, video_width = sequence.Width, video_height = sequence.Height,
            video_time_base_num = checked((int)sequence.FrameRate.Denominator),
            video_time_base_den = checked((int)sequence.FrameRate.Numerator),
            video_pixel_format = 0, audio_enabled = 1, audio_codec = video ? 12 : 13,
            audio_sample_rate = 48000, audio_channel_layout = 3, audio_bit_rate = 192000,
            export_length_num = checked((int)length.Numerator), export_length_den = checked((int)length.Denominator),
            video_rate_control = 1, video_quality = 18
        };
        byte[]? frozen = null;
        if (video)
        {
            var doc = ReadCaptions(id);
            frozen = captions ? doc.Encode() : doc.EncodeWithoutTracks();
        }
        return exports.Enqueue(path, () =>
        {
            var snapshot = new ProjectHandle(Native.project_deep_copy(project));
            if (snapshot.IsInvalid) throw new InvalidOperationException("Cannot snapshot project");
            return () =>
            {
                using (snapshot)
                {
                    cancel.ThrowIfCancellationRequested();
                    using var lease = new OpenFxRender.Lease(cancel);
                    cancel.ThrowIfCancellationRequested();
                    WriteNew(path, file => Encode(snapshot, id, file, options, frozen, progress, cancel), cancel);
                }
            };
        });
    }

    private static void WriteNew(string path, Action<string> write, CancellationToken cancel)
    {
        string parent = Path.GetDirectoryName(path)!;
        string stage = Path.Combine(parent, $".oak-export-{Guid.NewGuid():N}");
        if (OperatingSystem.IsWindows()) Directory.CreateDirectory(stage);
        else Directory.CreateDirectory(stage, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        string file = Path.Combine(stage, "render" + Path.GetExtension(path));
        try
        {
            write(file);
            if (new FileInfo(file).Length == 0) throw new IOException("Empty export");
            cancel.ThrowIfCancellationRequested();
            File.Move(file, path, overwrite: false);
        }
        finally
        {
            File.Delete(file);
            Directory.Delete(stage);
        }
    }

    private static void Encode(ProjectHandle project, ulong id, string file, EncodingParams options,
        byte[]? captions, IProgress<double>? progress, CancellationToken cancel)
    {
        if (Native.render_manager_is_initialized() == 0 && Native.render_manager_init(1) == 0)
            throw new InvalidOperationException("Cannot start renderer");
        var path = Utf8.GetBytes(file);
        ulong task;
        fixed (byte* p = path, c = captions)
            task = captions == null ? Native.task_export(project, id, p, (nuint)path.Length, &options)
                : Native.task_export_captions_v1(project, id, p, (nuint)path.Length, &options, c, (nuint)captions.Length);
        if (task == 0) throw new InvalidOperationException("Export task unavailable");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            while (Native.task_state(task) == 0)
            {
                // A new progressStart resets the worker's cancellation flag.
                // The exclusive host lease prevents these signals reaching a preview.
                if (cancel.IsCancellationRequested)
                {
                    if (OpenFxEnabled) Native.ofx_cancel_render();
                }
                else progress?.Report(Math.Clamp(Native.task_progress(task), 0, 1));
                Thread.Sleep(50);
            }
            bool ok = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!ok) throw new IOException(GraphText((p, n) => Native.task_error(task, p, n)));
        }
        finally { Native.task_release(task); }
    }
}
