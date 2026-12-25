using Quercus;
using Xunit;

public class TrackTests
{
    private static TimelineBlock Block(ulong id = 1, bool clip = true) =>
        new(id, "Clip", new(1001, 30000), new(1001, 10000), clip);

    [Theory]
    [InlineData(0, false)]
    [InlineData(1, false)]
    [InlineData(2, true)]
    [InlineData(3, false)]
    [InlineData(4, false)]
    public void ExactBoundaries(int index, bool expected) =>
        Assert.Equal(expected, Block().Spans(new(index * 1001, 30000)));

    [Fact]
    public void ProductsWiderThanInt64()
    {
        var block = new TimelineBlock(7, "", new(long.MaxValue - 2, long.MaxValue),
            new(long.MaxValue, long.MaxValue), true);
        Assert.True(block.Spans(new(long.MaxValue - 1, long.MaxValue)));
    }

    [Fact]
    public void SelectionIgnoresFrameGridButRejectsLockedOrMissingPartners()
    {
        TimelineTrack[] tracks =
        [
            new(3, TrackMedia.Video, 0, [Block(10), Block(11, false)], false, false, false),
            new(4, TrackMedia.Audio, 0, [Block(12) with { Start = new(1, 48000) }], false, false, false),
            new(5, TrackMedia.Video, 1, [Block(13)], true, false, false),
            new(6, TrackMedia.Subtitle, 0, [Block(14)], false, false, false)
        ];
        Assert.Equal([10UL], EditorSession.ResolveSelection(tracks, [10], _ => []));
        Assert.Equal([10UL, 12UL], EditorSession.ResolveSelection(tracks, [10, 10],
            id => id == 10 ? [12] : [10]).Order());
        Assert.Throws<InvalidOperationException>(() => EditorSession.ResolveSelection(tracks, [], _ => []));
        foreach (ulong id in new ulong[] { 11, 13, 14, 99 })
            Assert.Throws<InvalidOperationException>(() => EditorSession.ResolveSelection(tracks, [10], _ => [id]));
    }

    [Fact]
    public void OnlyUnlockedTargetedMediaClips()
    {
        TimelineTrack[] tracks =
        [
            new(3, TrackMedia.Video, 0, [Block(10), Block(11, false)], false, false, false),
            new(4, TrackMedia.Audio, 0, [Block(12)], false, true, false),
            new(5, TrackMedia.Video, 1, [Block(13)], true, false, false),
            new(6, TrackMedia.Subtitle, 0, [Block(14)], false, false, false),
            new(7, TrackMedia.Audio, 1, [Block(15)], false, false, true),
        ];
        var point = new Rational(1001, 15000);
        Assert.Empty(EditorSession.TargetClips(tracks, new HashSet<ulong>(), point));
        Assert.Equal([10UL, 12UL], EditorSession.TargetClips(tracks, new HashSet<ulong> { 3, 4, 5, 6, 9 }, point));
    }
}
