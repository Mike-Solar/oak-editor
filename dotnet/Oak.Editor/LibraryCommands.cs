using Avalonia.Controls;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private LibraryTarget? targetLibrary;

    // The engine caches live SQLite connections by URI. A short-lived helper
    // keeps those connections away from snapshots and the global undo stack.
    internal static int LibraryWorker()
    {
        try
        {
            using var input = new BinaryReader(Console.OpenStandardInput());
            string path = input.ReadString(), action = input.ReadString(), value = input.ReadString();
            var expected = (input.ReadUInt64(), input.ReadUInt64());
            // Deserialization and OVE staging can take seconds. Check the
            // original volume/file pair after both, at the native boundary.
            void Verify() => LibraryTarget.VerifyExpected(path, expected);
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

    private static async Task<string> ApplyRow(LibraryTarget target, string action, string value, byte[]? snapshot, string? name, string? expected)
    {
        target.Verify();
        var start = EditorProcess();
        start.ArgumentList.Add("--library-add");
        start.RedirectStandardInput = start.RedirectStandardOutput = start.RedirectStandardError = true;
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
        var result = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using (var stream = process.StandardInput.BaseStream)
        {
            using var header = new MemoryStream();
            using var writer = new BinaryWriter(header);
            writer.Write(target.Path);
            writer.Write(action);
            writer.Write(value);
            var identity = target.Identity;
            writer.Write(identity.Volume);
            writer.Write(identity.File);
            if (action is "rename" or "delete") writer.Write(expected ?? throw new InvalidDataException());
            if (action == "rename") writer.Write(name ?? throw new InvalidDataException());
            if (snapshot != null) writer.Write(snapshot.Length);
            await stream.WriteAsync(header.ToArray());
            if (snapshot != null) await stream.WriteAsync(snapshot);
        }
        await process.WaitForExitAsync();
        string id = (await result).Trim();
        if (process.ExitCode != 0 || !Guid.TryParse(id, out _))
            throw new IOException(Local("请刷新项目库以核实写入结果。", "Refresh the library to check the write result. ") + await error);
        return id;
    }

    private Control LibraryHeader(string path)
    {
        var name = Local("在此库中新建项目", "New project in this library");
        var create = ActionButton(name, () => AskValue(name, "", title =>
            opening = WriteLibrary(path, "new", title)));
        var import = ActionButton(Local("导入 OVE 副本", "Import OVE copy"), () => opening = ImportLibrary(path));
        return new StackPanel { Spacing = 6, Children = {
            new TextBlock { Text = path, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            new TextBlock { Text = Local("新建、导入、复制、重命名和删除会写入此数据库，可能升级其格式。打开项目仍使用独立副本。",
                "Creating, importing, duplicating, renaming or deleting writes to this database and may upgrade its format. Projects open as independent copies."),
                TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            Row(create, import) } };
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
            var backup = await target.BackupAsync(Path.Combine(OakPaths.Current.State, "library-backups"));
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
