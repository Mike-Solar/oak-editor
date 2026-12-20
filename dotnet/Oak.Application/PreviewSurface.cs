using Quercus;

namespace Oak.Application;

/// <summary>16:9 presentation raster. Logical coordinates stay fixed for multicam and overlays.</summary>
public static class PreviewSurface
{
    public const int Width = 640, Height = 360;

    // Use physical pixels, including fractional desktop scaling. Round up to
    // stable 16:9 buckets so splitter drags do not recreate a swapchain per pixel.
    public static (int Width, int Height) Raster(int sourceWidth, int sourceHeight,
        double viewportWidth, double viewportHeight, double scaling)
    {
        double physical = Math.Min(viewportWidth / 16, viewportHeight / 9) * scaling;
        double native = Math.Max(sourceWidth / 16d, sourceHeight / 9d);
        int units = double.IsFinite(physical) ? (int)Math.Clamp(Math.Ceiling(Math.Min(native, physical) / 10), 4, 24) : 4;
        return (units * 160, units * 90);
    }

    public static DisplayFrame Center(DisplayFrame frame, int canvasWidth = Width, int canvasHeight = Height)
    {
        if (canvasWidth is < 1 or > 3840 || canvasHeight is < 1 or > 2160)
            throw new ArgumentOutOfRangeException(nameof(canvasWidth));
        int w = frame.Width, h = frame.Height;
        if (w < 1 || w > canvasWidth || h < 1 || h > canvasHeight || frame.Pixels.Length != w * h * 4)
            throw new ArgumentException("Invalid preview frame layout", nameof(frame));
        if (w == canvasWidth && h == canvasHeight) return frame;

        var padded = new float[canvasWidth * canvasHeight * 4];
        int start = ((canvasHeight - h) / 2 * canvasWidth + (canvasWidth - w) / 2) * 4;
        for (int y = 0; y < h; y++)
            frame.Pixels.Span.Slice(y * w * 4, w * 4).CopyTo(padded.AsSpan(start + y * canvasWidth * 4));
        return new(canvasWidth, canvasHeight, frame.IsPq, padded);
    }
}
