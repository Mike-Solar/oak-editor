using Quercus;
using Xunit;

public class StillTests
{
    [Theory]
    [InlineData("frame.PNG", 0, false, true)]
    [InlineData("photo.JpEg", 0, false, true)]
    [InlineData("frame.jpg", 0, true, false)]
    [InlineData("animated.webp", 2, false, false)]
    [InlineData("animated.gif", 1, false, false)]
    [InlineData("video.mov", 0, false, false)]
    [InlineData("no_extension", 0, false, false)]
    public void OnlyUntimedImageFilesGetStillDuration(string path, int seconds, bool audio, bool expected) =>
        Assert.Equal(expected, EditorSession.IsStill(path, new(seconds, 1), audio));
}
