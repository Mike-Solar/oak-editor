using Quercus;
using Xunit;

public class ExportPresetTests
{
    [Theory]
    [InlineData(ExportPreset.H264, ".mp4")]
    [InlineData(ExportPreset.Wave, ".wav")]
    [InlineData(ExportPreset.ProRes, ".mov")]
    public void UsesMatchingContainer(ExportPreset preset, string extension) =>
        Assert.Equal(extension, EditorSession.ExportExtension(preset));

    [Fact]
    public void PathLimitCountsEncodedBytesAndReservesTheTerminator()
    {
        string path = new('字', 341);
        Assert.Equal(1023, EditorSession.ExportPath(path).Length);
        Assert.Throws<PathTooLongException>(() => EditorSession.ExportPath(path + "x"));
        Assert.Throws<PathTooLongException>(() => EditorSession.ExportPath(path + "🎬"));
        Assert.Throws<ArgumentException>(() => EditorSession.ExportPath("a\0b"));
        Assert.Throws<ArgumentException>(() => EditorSession.ExportPath(""));
    }

    [Fact]
    public void RejectsUnknownPreset() =>
        Assert.Throws<ArgumentOutOfRangeException>(() => EditorSession.ExportExtension((ExportPreset)99));
}
