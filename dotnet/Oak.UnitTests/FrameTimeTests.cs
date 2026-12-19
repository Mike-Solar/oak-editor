using Oak.Application;
using Quercus;
using Xunit;

public class FrameTimeTests
{
    [Theory]
    [InlineData(24, 1)]
    [InlineData(25, 1)]
    [InlineData(30, 1)]
    [InlineData(24000, 1001)]
    [InlineData(30000, 1001)]
    [InlineData(60000, 1001)]
    [InlineData(120, 1)]
    public void ResumeAlwaysChoosesFirstSampleInsideFrame(int n, int d)
    {
        var rate = new Rational(n, d);
        for (long frame = 0; frame < 500000; frame += 173)
        {
            long sample = FrameTime.FirstSample(frame, rate);
            Assert.Equal(frame, sample * n / (48000 * d));
            Assert.True((sample - 1) * n < frame * 48000 * d);
        }
    }

    [Theory]
    [InlineData(67, 2, 4)]
    [InlineData(1, 1, 2)]
    [InlineData(1000, 30, 60)]
    [InlineData(50, 2, 4)]
    public void ContainerTicksSnapBeforeChangingRate(int milliseconds, int sourceFrames, int targetFrames)
    {
        var length = FrameTime.SourceLength(new(milliseconds, 1000), new(30, 1));
        Assert.Equal(sourceFrames, FrameTime.Count(length, new(30, 1)));
        Assert.Equal(targetFrames, FrameTime.Count(length, new(60, 1)));
    }

    [Fact]
    public void InvalidRatesAndUnknownDurationsDoNotCreateClips()
    {
        Rational rate = new(24, 1);
        foreach (var unknown in new Rational[] { default, new(0, 1), new(-1, 1) })
        {
            Assert.Equal(default, FrameTime.SourceLength(rate, unknown));
            Assert.Equal(default, FrameTime.SourceLength(unknown, rate));
            Assert.Equal(0, FrameTime.Count(rate, unknown));
            Assert.Equal(0, FrameTime.Count(unknown, rate));
        }
        Assert.Throws<OverflowException>(() => FrameTime.Count(new(long.MaxValue, 1), rate));
        Assert.Throws<OverflowException>(() => FrameTime.FirstSample(long.MaxValue, new(30000, 1001)));
    }
}
