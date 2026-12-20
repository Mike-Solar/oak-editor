using Oak.Application;
using Xunit;

public sealed class StorageTests : IDisposable
{
    private readonly DirectoryInfo root = Directory.CreateTempSubdirectory();
    public void Dispose() => root.Delete(true);

    [Fact]
    public void RelativeAndEmptyXdgValuesUseDefaults()
    {
        var data = Path.Combine(root.FullName, "data");
        var paths = OakPaths.Unix(root.FullName, key => key switch
        {
            "XDG_DATA_HOME" => data, "XDG_CACHE_HOME" => "bad", "XDG_CONFIG_HOME" => "", _ => null
        });
        Assert.Equal(Path.Combine(data, "oak"), paths.Data);
        Assert.Equal(Path.Combine(root.FullName, ".cache", "oak"), paths.Cache);
        Assert.Equal(Path.Combine(root.FullName, ".config", "oak"), paths.Config);
        Assert.Equal(Path.Combine(root.FullName, ".local", "state", "oak"), paths.State);
    }

    [Fact]
    public void MigrateOncePerMinorWithoutOverwritingOrFollowingLinks()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var legacy = root.CreateSubdirectory(".oak");
        foreach (string folder in new[] { "i18n", "plugins", "memory", "cache", "logs", "config" })
            File.WriteAllText(Path.Combine(legacy.CreateSubdirectory(folder).FullName, "a"), folder);
        Directory.CreateDirectory(paths.Preview);
        File.WriteAllText(Path.Combine(paths.Preview, "last-library"), "x");
        Directory.CreateDirectory(paths.Config);
        File.WriteAllText(Path.Combine(paths.Config, "a"), "new");
        if (!OperatingSystem.IsWindows())
            Directory.CreateSymbolicLink(Path.Combine(legacy.FullName, "recursive"), root.FullName);
        Assert.Empty(paths.Migrate(new(0, 6)));
        Assert.Equal("cache", File.ReadAllText(Path.Combine(paths.Cache, "a")));
        Assert.Equal("new", File.ReadAllText(Path.Combine(paths.Config, "a")));
        Assert.Equal("x", File.ReadAllText(Path.Combine(paths.State, "last-library")));
        Assert.Equal("logs", File.ReadAllText(Path.Combine(paths.State, "logs", "a")));
        Assert.False(Directory.Exists(Path.Combine(paths.Data, "recursive")));
        foreach (var folder in new[] { "i18n", "plugins", "memory" })
            Assert.Equal(folder, File.ReadAllText(Path.Combine(paths.Data, folder, "a")));
        File.WriteAllText(Path.Combine(legacy.FullName, "later"), "later");
        Assert.Empty(paths.Migrate(new(0, 6, 1)));
        Assert.False(File.Exists(Path.Combine(paths.Data, "later")));
        Assert.Empty(paths.Migrate(new(0, 7)));
        Assert.True(File.Exists(Path.Combine(paths.Data, "later")));
        File.WriteAllText(Path.Combine(legacy.FullName, "obsolete"), "obsolete");
        Assert.Empty(paths.Migrate(new(0, 8)));
        Assert.False(File.Exists(Path.Combine(paths.Data, "obsolete")));
    }

    [Fact]
    public void RememberedDefaultMovesDuringTransitionOnly()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        string old = Path.Combine(paths.Config, "library.db");
        string custom = Path.Combine(root.FullName, "library.db");
        Assert.Equal(old, paths.ResolveRemembered(old, new(0, 6)));
        Directory.CreateDirectory(paths.Data);
        File.WriteAllText(paths.Library, "existing");
        Assert.Equal(paths.Library, paths.ResolveRemembered(old, new(0, 7)));
        Assert.Equal(custom, paths.ResolveRemembered(custom, new(0, 7)));
        Assert.Equal(old, paths.ResolveRemembered(old, new(0, 8)));
        string malformed = old + "\0";
        Assert.Equal(malformed, paths.ResolveRemembered(malformed, new(0, 6)));
    }

    [Fact]
    public void PreviewCacheAndRememberedLibrarySurviveTheEndOfMigration()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var cache = Path.Combine(Path.GetDirectoryName(paths.Preview)!, "cache", "oak-nativeaot");
        Directory.CreateDirectory(cache);
        File.WriteAllText(Path.Combine(cache, "proxy"), "video");
        Directory.CreateDirectory(paths.Preview);
        string old = Path.Combine(root.FullName, ".oak", "library.db");
        File.WriteAllText(Path.Combine(paths.Preview, "last-library"), old);
        Directory.CreateDirectory(paths.Data);
        File.WriteAllText(paths.Library, "already copied");
        Assert.Empty(paths.Migrate(new(0, 6)));
        Assert.Equal("video", File.ReadAllText(Path.Combine(paths.Cache, "proxy")));
        Assert.Equal(paths.Library, File.ReadAllText(Path.Combine(paths.State, "last-library")));
        Assert.Equal(old, File.ReadAllText(Path.Combine(paths.Preview, "last-library")));
    }

    [Fact]
    public void LinkedRootsAndDanglingMarkersCannotRedirectMigration()
    {
        if (OperatingSystem.IsWindows()) return;
        var paths = OakPaths.Unix(root.FullName, _ => null);
        string other = root.CreateSubdirectory("external").FullName;
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Data)!);
        Directory.CreateSymbolicLink(paths.Data, other);
        File.WriteAllText(Path.Combine(root.CreateSubdirectory(".oak").FullName, "notes"), "x");
        Assert.NotEmpty(paths.Migrate(new(0, 6)));
        Assert.Empty(Directory.GetFileSystemEntries(other));
        Directory.Delete(paths.Data);
        Directory.CreateDirectory(paths.State);
        var outside = Path.Combine(other, "outside");
        File.CreateSymbolicLink(Path.Combine(paths.State, "imported-v0.6"), outside);
        Assert.NotEmpty(paths.Migrate(new(0, 6)));
        Assert.False(File.Exists(outside));
    }

    [Fact]
    public void RetryFailedImportAndPreservePreferencesOnInvalidEdit()
    {
        var paths = OakPaths.Unix(root.FullName, _ => null);
        var source = root.CreateSubdirectory(".oak");
        File.WriteAllText(Path.Combine(source.FullName, "notes"), "keep");
        Directory.CreateDirectory(Path.GetDirectoryName(paths.Data)!);
        File.WriteAllText(paths.Data, "blocked");
        Assert.NotEmpty(paths.Migrate(new(0, 7)));
        File.Delete(paths.Data);
        Assert.Empty(paths.Migrate(new(0, 7)));
        Assert.Equal("keep", File.ReadAllText(Path.Combine(paths.Data, "notes")));
        var file = Path.Combine(paths.Config, "preferences.json");
        Assert.Equal(new EditorPreferences(), EditorPreferences.Read(file));
        var settings = new EditorPreferences("fr", 640, 360, 2, 17, false, false, true);
        settings.Save(file);
        Assert.Throws<ArgumentException>(() => (settings with { Width = 721 }).Save(file));
        Assert.Equal(settings, EditorPreferences.Read(file));
        File.WriteAllText(file, "{");
        Assert.Equal(new EditorPreferences(), EditorPreferences.Read(file));
    }
}
