namespace Quercus;

public readonly record struct VideoSource(ulong Footage, string Path, Rational MediaIn, int Width, int Height);

public sealed unsafe partial class EditorSession
{
    /// <summary>Source thumbnail in the SDR UI colour space, independent of the HDR monitor view.</summary>
    public Task<DisplayFrame> ThumbnailAsync(ulong footage, Rational time, int width, int height,
        CancellationToken cancel = default)
    {
        ArgumentOutOfRangeException.ThrowIfGreaterThan(width, 512);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(height, 512);
        return RenderAsync(footage, null, time, width, height, cancel, thumbnail: true);
    }

    private static void RenderThumbnail(ProjectHandle project, ulong viewer, Rational time, int width,
        int height, float* data, nuint count, CancellationToken cancel)
    {
        ulong task = Native.task_thumbnail_render(project, viewer, time, width, height);
        if (task == 0) throw new InvalidDataException("Cannot start thumbnail");
        try
        {
            using var registration = cancel.Register(() => Native.task_cancel(task));
            bool success = Native.task_wait(task) != 0;
            cancel.ThrowIfCancellationRequested();
            if (!success) throw new InvalidDataException("Thumbnail render failed");
            nint frame = Native.task_take_thumbnail(task);
            if (frame == 0) throw new InvalidDataException("Missing thumbnail");
            try
            {
                ThumbnailInfo info;
                if (Native.thumbnail_info(frame, &info) == 0 || info.width != width || info.height != height ||
                    info.pixel_count != count || Native.thumbnail_copy_pixels(frame, data, count) != count)
                    throw new InvalidDataException("Invalid thumbnail buffer");
            }
            finally { Native.thumbnail_release(frame); }
        }
        finally { Native.task_release(task); }
    }
}
