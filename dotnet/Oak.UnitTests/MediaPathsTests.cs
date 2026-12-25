using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public sealed class MediaPathsTests
{
    [Fact]
    public void MappingRoundTripUsesLongestPrefixAndWholeDirectories()
    {
        string directory = Directory.CreateTempSubdirectory().FullName;
        string file = Path.Combine(directory, "mappings.json");
        string previous = Environment.GetEnvironmentVariable("OAK_PATH_MAPPINGS");
        try
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", file);
            MediaPaths.Save([
                new MediaPathMapping("/media", "/local"),
                new MediaPathMapping("/media/team", "/other"),
            ]);
            Assert.Equal("/other/shot.mov", MediaPaths.Resolve("/media/team/shot.mov"));
            Assert.Equal("/local/shot.mov", MediaPaths.Resolve("/media/shot.mov"));
            Assert.Equal("/local/teamwork/shot.mov", MediaPaths.Resolve("/media/teamwork/shot.mov"));
            MediaPaths.Add(new MediaPathMapping("/media/team", "/final"));
            Assert.Equal("/final/shot.mov", MediaPaths.Resolve("/media/team/shot.mov"));
            Assert.Equal(2, MediaPaths.Load().Count);
        }
        finally
        {
            Environment.SetEnvironmentVariable("OAK_PATH_MAPPINGS", previous);
            Directory.Delete(directory, true);
        }
    }

    [Fact]
    public void CommonRootStopsAtDirectoryBoundaries()
    {
        Assert.Equal("/media/team", MediaPaths.CommonRoot([
            "/media/team/a.mov", "/media/team/b.mov", "/media/team/nested/c.mov",
        ]));
        Assert.Equal("/media", MediaPaths.CommonRoot([
            "/media/team/a.mov", "/media/other/b.mov",
        ]));
        Assert.Equal("", MediaPaths.CommonRoot([]));
    }
}
