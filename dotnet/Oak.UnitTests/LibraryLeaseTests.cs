using Oak.Application;
using Xunit;

public sealed class LibraryLeaseTests
{
    [Fact]
    public void WriterLeaseFollowsFileAndNormalizedProjectId()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var root = directory.FullName;
            string file = Path.Combine(root, "library.db");
            File.WriteAllText(file, "source");
            using var target = new LibraryTarget(file);
            var uuid = Guid.NewGuid();
            using (var first = LibraryLease.Acquire(root, target, uuid.ToString("B")))
            {
                using var other = LibraryLease.Acquire(root, target, Guid.NewGuid().ToString());
                Assert.Throws<IOException>(() => LibraryLease.Acquire(root, target, uuid.ToString("D")));
            }
            using (LibraryLease.Acquire(root, target, uuid.ToString("N"))) { }
            File.Move(file, file + ".bak");
            File.WriteAllText(file, "replacement");
            Assert.Throws<IOException>(() => LibraryLease.Acquire(root, target, uuid.ToString()));
            Assert.Equal("replacement", File.ReadAllText(file));
        }
        finally { directory.Delete(true); }
    }
}
