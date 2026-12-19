using Quercus;

namespace Oak.Application;

/// <summary>Per-document recovery files in the migration profile. Call from
/// the editor thread, between commands, including the initial capture.</summary>
public sealed class RecoveryJournal : IDisposable
{
    private readonly EditorSession editor;
    private readonly string directory;
    private readonly TimeProvider clock;
    private readonly TimeSpan interval;
    private readonly EditSubscription edits;
    private long checkpoint;
    private long undoPosition;
    private bool pending;
    private bool closed;
    public Guid Id { get; } = Guid.NewGuid();

    public RecoveryJournal(EditorSession editor, string directory, TimeSpan interval, TimeProvider? clock = null)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(interval, TimeSpan.Zero);
        this.editor = editor;
        this.directory = Path.GetFullPath(directory);
        this.clock = clock ?? TimeProvider.System;
        this.interval = interval;
        checkpoint = this.clock.GetTimestamp();
        undoPosition = EditHistory.Position;
        edits = editor.Subscribe();
        pending = true;
    }

    private static string Location(string directory, Guid id) =>
        Path.Combine(Path.GetFullPath(directory), $"oak-recovery-{id:N}.ove");

    public static IEnumerable<Guid> Find(string directory)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(directory); }
        catch (FileNotFoundException) { yield break; }
        catch (DirectoryNotFoundException) { yield break; }
        if (!attributes.HasFlag(FileAttributes.Directory))
            throw new IOException("Recovery location is not a directory");
        foreach (string file in Directory.EnumerateFiles(directory, "oak-recovery-*.ove"))
        {
            string stem = Path.GetFileNameWithoutExtension(file);
            if (Guid.TryParseExact(stem["oak-recovery-".Length..], "N", out Guid id))
                yield return id;
        }
    }

    public static EditorSession Recover(string directory, Guid id) =>
        EditorSession.RestoreOve(File.ReadAllBytes(Location(directory, id)));

    /// <summary>Return true only after a changed session has been checkpointed.</summary>
    public bool Tick()
        => Checkpoint(false);

    internal void Invalidate() => pending = true;

    public bool Flush() => Checkpoint(true);

    private bool Checkpoint(bool force)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        while (edits.TryRead(out _)) pending = true;
        long position = EditHistory.Position;
        if (position != undoPosition) pending = true;
        if (!pending || (!force && clock.GetElapsedTime(checkpoint) < interval)) return false;
        var snapshot = force ? editor.CaptureOve() : editor.TryCaptureOve();
        if (snapshot == null) return false;
        Directory.CreateDirectory(directory);
        WriteSnapshot(Location(directory, Id), snapshot, replace: true);
        undoPosition = position;
        pending = false;
        checkpoint = clock.GetTimestamp();
        return true;
    }

    /// <summary>Never overwrite an existing project when saving a copy.</summary>
    public void SaveCopy(string path)
    {
        ObjectDisposedException.ThrowIf(closed, this);
        if (!string.Equals(Path.GetExtension(path), ".ove", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Expected an .ove path", nameof(path));
        WriteSnapshot(Path.GetFullPath(path), editor.CaptureOve(), replace: false);
    }

    private static void WriteSnapshot(string target, byte[] data, bool replace)
    {
        var temp = Path.Combine(Path.GetDirectoryName(target)!, $".oak-{Guid.NewGuid():N}.tmp");
        var options = new FileStreamOptions { Mode = FileMode.CreateNew, Access = FileAccess.Write, Share = FileShare.None };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        var stream = new FileStream(temp, options);
        try
        {
            using (stream)
            {
                stream.Write(data);
                stream.Flush(flushToDisk: true);
            }
            File.Move(temp, target, overwrite: replace);
        }
        catch
        {
            File.Delete(temp);
            throw;
        }
    }

    public void Dispose() => Close();

    /// <summary>Keep the checkpoint by default. Discard only after an explicit clean close.</summary>
    public void Close(bool discard = false)
    {
        if (closed) return;
        if (discard)
        {
            try { File.Delete(Location(directory, Id)); }
            catch (DirectoryNotFoundException) { }
        }
        edits.Dispose();
        closed = true;
    }
}
