using Oak.Application;
using Xunit;

public class EditorOptionsTests
{
    [Fact]
    public void DefaultDoesNotLaunchAnExtension()
    {
        Assert.Null(EditorOptions.Parse([]).ReadManifest);
        var options = EditorOptions.Parse(["--ofx", "file.toml"]);
        Assert.Null(options.ReadManifest);
        Assert.Equal(["--ofx", "file.toml"], options.Remaining);
    }

    [Fact]
    public void OneExplicitPathIsResolvedWithoutShellExpansion()
    {
        string path = Path.Combine("插件 $HOME", "plugin.toml");
        var options = EditorOptions.Parse(["--ofx", "--opp-read", path, "tail"]);
        Assert.Equal(Path.GetFullPath(path), options.ReadManifest);
        Assert.Equal(["--ofx", "tail"], options.Remaining);
    }

    [Fact]
    public void MissingAmbiguousOrRepeatedOptionsFailClosed()
    {
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", " "]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "--ofx"]));
        Assert.Throws<ArgumentException>(() => EditorOptions.Parse(["--opp-read", "a", "--opp-read", "b"]));
    }
}
