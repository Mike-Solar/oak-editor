namespace Oak.Application;

/// <summary>Coordinate Oak instances on this account. The database also
/// checks the journal revision atomically for writers outside this lock.</summary>
public static class LibraryLease
{
    public static FileStream Acquire(string state, LibraryTarget target, string uuid)
    {
        var id = Guid.Parse(uuid);
        var (volume, file) = target.Identity;
        var directory = Path.Combine(state, "library-locks");
        Directory.CreateDirectory(directory);
        target.Verify();
        // Keep the zero-byte lock file. Unlinking on close could give a
        // second opener a different inode while another process holds it.
        return new FileStream(Path.Combine(directory, $"{volume:x}-{file:x}-{id:N}.lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }
}
