using Quercus;
using Xunit;

public sealed class WaveformTests
{
    [Fact]
    public void EnvelopeClipsToSourceAndPreservesPeaks()
    {
        var w = new Waveform([new(-.25f, .1f), new(-.1f, .9f), new(-.5f, .2f)], 2);
        Assert.Equal(new AudioPeak(-.25f, .1f), w.Range(-1, .5));
        Assert.Equal(new AudioPeak(-.1f, .9f), w.Range(.51, .52));
        Assert.Equal(new AudioPeak(-.5f, .9f), w.Range(2, .49));
        Assert.Equal(default, w.Range(-1, 0));
        Assert.Equal(default, w.Range(1.5, 2));
        Assert.Equal(default, w.Range(.2, .2));
        Assert.Equal(default, w.Range(double.NaN, 0));
    }

    [Theory]
    [InlineData(false, 2, 5)]
    [InlineData(true, 2, 11)]
    [InlineData(false, 0, 3)]
    public void SourceMapping(bool backwards, double speed, double expected) =>
        Assert.Equal(expected, new AudioSource("clip", 3, 10, speed, backwards).Time(1));

    [Fact]
    public void RejectInvalidRequestsBeforeSubmission()
    {
        Assert.Throws<ArgumentException>(() => Waveform.Extract(""));
        Assert.Throws<ArgumentOutOfRangeException>(() => Waveform.Extract("clip", -1));
        Assert.Throws<OperationCanceledException>(() => Waveform.Extract("clip", cancel: new(true)));
    }
}
