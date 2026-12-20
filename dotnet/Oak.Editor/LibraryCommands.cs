using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private LibraryTarget? targetLibrary;
    private sealed class LibraryBusy(string message) : IOException(message);
    private Avalonia.Controls.ContentControl contention = new();

    // The engine caches live SQLite connections by URI. A short-lived helper
    // keeps those connections away from snapshots and the global undo stack.
    internal static int LibraryWorker()
    {
        try
        {
            using var input = new BinaryReader(Console.OpenStandardInput());
            string path = input.ReadString(), action = input.ReadString(), value = input.ReadString();
            EditorSession.ConfigureSnapshotInterval(input.ReadInt32());
            var expected = (input.ReadUInt64(), input.ReadUInt64());
            // Deserialization and OVE staging can take seconds. Check the
            // original volume/file pair after both, at the native boundary.
            void Verify() => LibraryTarget.VerifyExpected(path, expected);
            if (action is "commit" or "acquire" or "renew" or "release")
            {
                var revision = new LibraryRevision(value, input.ReadInt64(), input.ReadInt64());
                var session = new Guid(input.ReadBytes(16));
                if (action != "commit")
                {
                    Verify();
                    var op = action switch { "acquire" => WriterOperation.Acquire, "renew" => WriterOperation.Renew,
                        _ => WriterOperation.Release };
                    var busy = EditorSession.WriterLease(path, revision, session, input.ReadString(), op);
                    // ASCII framing also works with non-UTF-8 Windows consoles.
                    Console.Write(busy is { } held ? held.SecondsLeft.ToString(System.Globalization.CultureInfo.InvariantCulture)
                        + "/" + Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(held.Owner)) : "0");
                    return 0;
                }
                int count = input.ReadInt32();
                var data = input.ReadBytes(count);
                if (data.Length != count) throw new EndOfStreamException();
                using var project = EditorSession.RestoreOve(data);
                Verify();
                Console.Write(project.CommitLeased(path, revision, Verify, session).ToString(System.Globalization.CultureInfo.InvariantCulture));
                return 0;
            }
            string id = action switch
            {
                "rename" => EditorSession.RenameLibraryEntry(path, new(value, input.ReadString()), input.ReadString(), Verify),
                "delete" => EditorSession.DeleteLibraryEntry(path, new(value, input.ReadString()), Verify),
                "new" => EditorSession.CreateLibraryEntry(path, value, Verify),
                "duplicate" => EditorSession.DuplicateLibraryEntry(path, value, Verify),
                "import" => EditorSession.ImportLibraryEntry(path, value, Verify),
                "copy" => EditorSession.CopyToLibrary(path, input.ReadBytes(input.ReadInt32()), value, Verify),
                _ => throw new InvalidDataException()
            };
            Console.Write(id);
            return 0;
        }
        catch (Exception error) { Console.Error.WriteLine(error.Message); return 1; }
    }

    private async Task<string> ApplyRow(LibraryTarget target, string action, string value, byte[]? snapshot, string? name, string? expected, LibraryRevision? revision = null, Guid? session = null)
    {
        target.Verify();
        var start = EditorProcess();
        start.ArgumentList.Add("--library-add");
        if (EditorSession.OpenFxEnabled && action is "commit" or "copy" or "import")
            start.ArgumentList.Add("--ofx");
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
        var result = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        bool managing = action is "acquire" or "renew" or "release";
        using var deadline = new CancellationTokenSource(managing ? TimeSpan.FromSeconds(8) : TimeSpan.FromMinutes(2));
        // Cancellation of a blocked OS pipe write is not guaranteed. A
        // separate callback must be able to release the writer on timeout.
        using var watchdog = deadline.Token.Register(() =>
        {
            try { if (!process.HasExited) process.Kill(entireProcessTree: true); }
            catch (Exception e) { Console.Error.WriteLine(e.Message); }
        });
        string id;
        try
        {
            using (var stream = process.StandardInput.BaseStream)
            {
                using var header = new MemoryStream();
                using var writer = new BinaryWriter(header);
                writer.Write(target.Path);
                writer.Write(action);
                writer.Write(value);
                writer.Write(preferences.SnapshotSeconds);
                var identity = target.Identity;
                writer.Write(identity.Volume);
                writer.Write(identity.File);
                if (action is "rename" or "delete") writer.Write(expected ?? throw new InvalidDataException());
                if (action == "rename") writer.Write(name ?? throw new InvalidDataException());
                if (revision is { } token)
                {
                    writer.Write(token.Row);
                    writer.Write(token.Sequence);
                    writer.Write((session ?? writerSession).ToByteArray());
                    if (managing) writer.Write(name ?? "Oak");
                }
                if (snapshot != null) writer.Write(snapshot.Length);
                await stream.WriteAsync(header.ToArray(), deadline.Token);
                if (snapshot != null) await stream.WriteAsync(snapshot, deadline.Token);
            }
            await process.WaitForExitAsync(deadline.Token);
            id = (await result.WaitAsync(deadline.Token)).Trim();
            await error.WaitAsync(deadline.Token);
        }
        catch (Exception failure)
        {
            // Cancellation cannot prove whether COMMIT already ran. Stop the
            // helper before dropping the lease and never retry this snapshot.
            if (!process.HasExited)
            {
                try { process.Kill(entireProcessTree: true); }
                catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(10));
            }
            throw new IOException(Local("写入结果未知，请重新打开项目库。", "Write outcome unknown. Reopen the library."), failure);
        }
        if (managing && process.ExitCode == 0 && id.Split('/', 2) is [var left, var encoded] && long.TryParse(left, out var seconds))
        {
            string holder = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
            throw new LibraryBusy(Labels.Translate("manager.lease.busy", Local(
                "项目当前由 {owner} 占用，当前租期剩余 {seconds} 秒。",
                "This project is locked by {owner}. Current lease remaining {seconds}s."))
                .Replace("{seconds}", seconds.ToString()).Replace("{owner}", holder));
        }
        if (process.ExitCode != 0 || (managing && id != "0") || (revision.HasValue
            ? !long.TryParse(id, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out _)
            : !Guid.TryParse(id, out _)))
            throw new IOException(Local("请刷新项目库以核实写入结果。", "Refresh the library to check the write result. ") + await error);
        return id;
    }

    private Control LibraryHeader(string path)
    {
        var name = Local("在此库中新建项目", "New project in this library");
        var create = ActionButton(name, () => AskValue(name, "", title =>
            opening = WriteLibrary(path, "new", title)));
        var import = ActionButton(Local("导入 OVE 副本", "Import OVE copy"), () => opening = ImportLibrary(path));
        contention = new();
        return new StackPanel { Spacing = 6, Children = {
            new TextBlock { Text = path, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = Local("新建、导入、复制、重命名和删除会写入此数据库，可能升级其格式。打开项目仍使用独立副本。",
                "Creating, importing, duplicating, renaming or deleting writes to this database and may upgrade its format. Projects open as independent copies."),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            Row(create, import), contention } };
    }

    private async Task ImportLibrary(string path)
    {
        if (picking || document != null) return;
        try
        {
            picking = true;
            string? file;
            try { file = await chooseFile(Operation.LibraryImport); }
            finally { picking = false; }
            if (file != null) await WriteLibrary(path, "import", file);
        }
        catch (Exception error) { status.Text = error.Message; }
    }

    // A write cannot be retried or cancelled once handed to Quercus. Report
    // an already-committed UUID even when refreshing the SQLite snapshot fails.
    private async Task WriteLibrary(string path, string action, string value, byte[]? snapshot = null, string? name = null, string? expected = null)
    {
        if (picking || windowClosed || targetLibrary is not { } target || path != target.Path) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        string? id = null;
        try
        {
            status.Text = Local("正在写入项目库", "Writing to library");
            using var lease = action is "delete" or "rename" ? LibraryLease.Acquire(WorkspaceState, target, value) : null;
            var backup = await target.BackupAsync(Path.Combine(WorkspaceState, "library-backups"));
            // Once a write starts its outcome may be unknown even on IPC
            // failure. Never leave an obsolete snapshot open for more edits.
            if (document == null) ReleaseLibrary();
            try { id = await ApplyRow(target, action, value, snapshot, name, expected); }
            finally
            {
                if (document == null)
                {
                    await LoadLibrary(path);
                    if (library == null)
                        throw new IOException(Local("刷新已取消，请重新打开项目库。", "Refresh cancelled. Reopen the library."));
                }
            }
            status.Text = $"{Labels.Saved}   {path}   {id}   ·   {backup}";
        }
        catch (Exception error)
        {
            status.Text = id == null ? error.Message : $"{Labels.Saved}   {id}   {error.Message}";
        }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private void CopyToLibrary()
    {
        if (targetLibrary?.Path is not string path || picking) return;
        AskValue(Local("另存为库中新项目", "Save as new library project") + " — " + path, document.ProjectName, name =>
        {
            EnsureApplied();
            sequenceViewer.EndOverlay();
            var snapshot = document.LibraryCopy();
            opening = WriteLibrary(path, "copy", name, snapshot);
        });
    }
}
