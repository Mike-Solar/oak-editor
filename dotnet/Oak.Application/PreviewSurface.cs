using Quercus;

namespace Oak.Application;

/// <summary>Fixed raster passed to the native presenter, which reads exactly Width × Height RGBA.</summary>
public static class PreviewSurface
{
    public const int Width = 640, Height = 360;

    public static DisplayFrame Center(DisplayFrame frame)
    {
        int w = frame.Width, h = frame.Height;
        if (w < 1 || w > Width || h < 1 || h > Height || frame.Pixels.Length != w * h * 4)
            throw new ArgumentException("Invalid preview frame layout", nameof(frame));
        if (w == Width && h == Height) return frame;

        var padded = new float[Width * Height * 4];
        int start = ((Height - h) / 2 * Width + (Width - w) / 2) * 4;
        for (int y = 0; y < h; y++)
            frame.Pixels.Span.Slice(y * w * 4, w * 4).CopyTo(padded.AsSpan(start + y * Width * 4));
        return new(Width, Height, frame.IsPq, padded);
    }
}
