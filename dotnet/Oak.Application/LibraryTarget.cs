using Microsoft.Win32.SafeHandles;

namespace Oak.Application;

/// <summary>Keep the identity of the library selected in the manager, even
/// after we detach the editing session and close the temporary read copy.</summary>
public sealed class LibraryTarget : IDisposable
{
    private readonly SafeFileHandle original;
    public string Path { get; }

    public LibraryTarget(string path)
    {
        Path = System.IO.Path.GetFullPath(path);
        original = ProjectFileIdentity.Pin(Path);
    }

    public (ulong Volume, ulong File) Identity => ProjectFileIdentity.Id(original);

    public static void VerifyExpected(string path, (ulong Volume, ulong File) expected)
    {
        using var current = ProjectFileIdentity.Pin(path);
        if (ProjectFileIdentity.Id(current) != expected)
            throw new IOException("The library was replaced during transfer");
    }

    public void Verify()
    {
        using var current = ProjectFileIdentity.Pin(Path);
        if (!ProjectFileIdentity.Same(original, current))
            throw new IOException("The library was replaced. Open it again before writing.");
    }

    public async Task<string> BackupAsync(string root)
    {
        Verify();
        Directory.CreateDirectory(root);
        string file = System.IO.Path.Combine(root, $"{DateTime.UtcNow:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.db");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (new FileStream(file, options)) { }
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        await Task.Run(() => LibrarySnapshot.Backup(Path, file, timeout.Token, null));
        using var check = await LibrarySnapshot.CreateAsync(file, timeout.Token);
        Verify();
        return file;
    }

    public void Dispose() => original.Dispose();
}
