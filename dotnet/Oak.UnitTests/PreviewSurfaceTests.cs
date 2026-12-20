using Oak.Application;
using Quercus;
using Xunit;

public class PreviewSurfaceTests
{
    [Theory]
    [InlineData(3840, 2160, 3840, 2160, 1, 3840, 2160)]
    [InlineData(3840, 2160, 1920, 1080, 2, 3840, 2160)]
    [InlineData(3840, 2160, 1280, 720, 1.5, 1920, 1080)]
    [InlineData(3840, 2160, 925, 752, 1, 960, 540)]
    [InlineData(7680, 4320, 7680, 4320, 1, 3840, 2160)]
    [InlineData(1920, 1080, 3840, 2160, 1, 1920, 1080)]
    [InlineData(3840, 2160, 0, 0, 1, 640, 360)]
    [InlineData(640, 360, 640, 360, double.NaN, 640, 360)]
    public void PhysicalRaster(int w, int h, int vw, int vh, double scale, int rw, int rh) =>
        Assert.Equal((rw, rh), PreviewSurface.Raster(w, h, vw, vh, scale));

    [Fact]
    public void UhdPassesThroughWithoutDownsampling()
    {
        var frame = new DisplayFrame(3840, 2160, false, new float[3840 * 2160 * 4]);
        Assert.Same(frame, PreviewSurface.Center(frame, 3840, 2160));
        Assert.Throws<ArgumentOutOfRangeException>(() => PreviewSurface.Center(frame, 3841, 2160));
        Assert.Throws<ArgumentOutOfRangeException>(() => PreviewSurface.Center(frame, 3840, 0));
    }

    [Fact]
    public void FullPreviewKeepsOriginalPixels()
    {
        var frame = new DisplayFrame(640, 360, true, new float[640 * 360 * 4]);
        Assert.Same(frame, PreviewSurface.Center(frame));
    }

    [Theory]
    [InlineData(1, 2, false)]
    [InlineData(640, 357, true)]
    [InlineData(639, 360, false)]
    public void CenterPreservesEveryChannelAndLeavesUnusedRowsAndColumnsBlack(int w, int h, bool pq)
    {
        var pixels = new float[w * h * 4];
        for (int i = 0; i < pixels.Length; i++) pixels[i] = i + 1;
        var frame = PreviewSurface.Center(new(w, h, pq, pixels));
        Assert.Equal((640, 360, pq, 640 * 360 * 4), (frame.Width, frame.Height, frame.IsPq, frame.Pixels.Length));
        int left = (640 - w) / 2, top = (360 - h) / 2;
        for (int y = 0; y < 360; y++)
        {
            var row = frame.Pixels.Span.Slice(y * 640 * 4, 640 * 4);
            if (y < top || y >= top + h) Assert.False(row.ContainsAnyExcept(0f));
            else
            {
                Assert.False(row[..(left * 4)].ContainsAnyExcept(0f));
                Assert.True(row.Slice(left * 4, w * 4).SequenceEqual(pixels.AsSpan((y - top) * w * 4, w * 4)));
                Assert.False(row[((left + w) * 4)..].ContainsAnyExcept(0f));
            }
        }
    }

    [Theory]
    [InlineData(0, 1, 0)]
    [InlineData(1, 0, 0)]
    [InlineData(641, 1, 2564)]
    [InlineData(1, 361, 1444)]
    [InlineData(640, 360, 1)]
    [InlineData(1, 1, 5)]
    public void RejectsMalformedFramesBeforeNativeUpload(int w, int h, int length) =>
        Assert.Throws<ArgumentException>(() => PreviewSurface.Center(new(w, h, false, new float[length])));
}
