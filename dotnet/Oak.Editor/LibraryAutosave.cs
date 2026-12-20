using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private FileStream? libraryLease;
    private LibraryRevision liveRevision;
    private Task<bool>? pendingCommit;

    // Normal entry clicks open detached working copies. Only this explicit
    // command opts into writing an existing row, after taking a backup.
    private async Task OpenLive(LibrarySnapshot snapshot, LibraryTarget target, int index)
    {
        if (picking || document != null || snapshot != library || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        FileStream? lease = null;
        try
        {
            var entry = snapshot.Projects[index];
            lease = LibraryLease.Acquire(WorkspaceState, target, entry.Uuid);
            var backup = await target.BackupAsync(Path.Combine(WorkspaceState, "library-backups"));
            var (token, data) = await Task.Run(async () =>
            {
                var original = snapshot.Revision(index);
                using var latest = await LibrarySnapshot.CreateAsync(backup);
                int row = latest.Projects.ToList().IndexOf(entry);
                if (row < 0 || latest.Revision(row) != original)
                    throw new IOException(Local("项目已变化，请重新打开项目库。", "Project changed. Reopen the library."));
                return (original, snapshot.ReadProject(index));
            });
            target.Verify();
            Begin(EditorSession.RestoreOve(data));
            libraryLease = lease;
            lease = null;
            liveRevision = token;
            Title = Labels.WindowTitle + Local(" · 项目库自动保存 · ", " · Library autosave · ") + entry.Name;
            status.Text = Local("已开启项目库自动保存", "Library autosave enabled") + $" · {entry.Name} · {backup}";
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { lease?.Dispose(); picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private void DetachLibrary()
    {
        libraryLease?.Dispose();
        libraryLease = null;
        if (!windowClosed) Title = Labels.WindowTitle;
    }

    // Coalesce saves while allowing edits to continue. Ctrl+S and Close wait
    // for any older commit, then send the latest checkpoint if still dirty.
    private async Task<bool> SaveLive(bool automatic = false)
    {
        if (pendingCommit is { IsCompleted: false } previous && !await previous) return false;
        if (libraryLease == null) return false;
        if (!document.Dirty) return true;
        pendingCommit = CommitLive(automatic);
        return await pendingCommit;
    }

    private async Task<bool> CommitLive(bool automatic)
    {
        try
        {
            var snapshot = document.LibraryCheckpoint(!automatic);
            if (snapshot == null) return true;
            long revision = document.Revision;
            var target = targetLibrary!;
            var next = await ApplyRow(target, "commit", liveRevision.Uuid, snapshot, null, null, liveRevision);
            target.Verify();
            liveRevision = liveRevision with { Sequence = long.Parse(next, System.Globalization.CultureInfo.InvariantCulture) };
            document.AcknowledgeLibrarySave(revision);
            status.Text = $"{Labels.Saved} · {target.Path} · {liveRevision.Sequence}";
            return true;
        }
        catch (Exception error)
        {
            // An IPC failure may have occurred after commit. Keep local edits
            // and never switch to a fresh revision behind the user's back.
            DetachLibrary();
            Title = Labels.WindowTitle + Local(" · 回写已停止，请另存副本", " · Autosave stopped, save a copy");
            status.Text = Local("已停止回写，请另存副本。", "Library autosave stopped. Save a copy. ") + error.Message;
            return false;
        }
    }

    private async Task<bool> FinishLibraryEdits()
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (EditorSession.OpenFxEnabled)
            {
                transport.Stop();
                await DrainPreview();
            }
            return await SaveLive();
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; return false; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private async void CloseAfterLibrarySave()
    {
        // A synchronously rejected save must not re-enter Window.Closing.
        if (await FinishLibraryEdits() && !windowClosed)
            Avalonia.Threading.Dispatcher.UIThread.Post(Close);
    }
}
