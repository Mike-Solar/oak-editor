using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private bool HasWriterLease => writerSession != Guid.Empty;
    private LibraryRevision liveRevision;
    private Task<bool>? pendingCommit;
    private Guid writerSession;
    private long nextHeartbeat;
    private Task? renewing;

    private Task<string> LeaseRequest(LibraryTarget target, LibraryRevision revision, Guid session, string action) =>
        ApplyRow(target, action, revision.Uuid, null, Environment.UserName, null, revision, session);

    private void Heartbeat()
    {
        if (Environment.TickCount64 < nextHeartbeat || renewing is { IsCompleted: false }) return;
        nextHeartbeat = Environment.TickCount64 + 20_000;
        renewing = RenewWriter(targetLibrary!, liveRevision, writerSession);
    }

    private async Task RenewWriter(LibraryTarget target, LibraryRevision revision, Guid session)
    {
        try { await LeaseRequest(target, revision, session, "renew"); }
        catch (Exception error)
        {
            if (pendingCommit is { IsCompleted: false } commit) await commit;
            if (writerSession != session || windowClosed) return;
            DetachLibrary();
            Title = Labels.WindowTitle + Local(" · 回写已停止，请另存副本", " · Autosave stopped, save a copy");
            status.Text = Labels.Translate("manager.lease.lost",
                Local("写锁已失效，请另存副本。", "Writer lease lost. Save a copy.")) + " " + error.Message;
        }
    }

    // A process exiting during release is safe because the lease expires.
    // Never let a delayed release from an old window unlock a newer session.
    private async Task ReleaseWriter(LibraryTarget target, LibraryRevision revision, Guid session)
    {
        try { await LeaseRequest(target, revision, session, "release"); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
    }

    // Normal entry clicks open detached working copies. Only this explicit
    // command opts into writing an existing row, after taking a backup.
    private async Task OpenLive(LibrarySnapshot snapshot, LibraryTarget target, int index)
    {
        if (picking || document != null || snapshot != library || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        contention.Content = null;
        try
        {
            var entry = snapshot.Projects[index];
            // Another writer may have saved since the manager opened. Take
            // the revision and bytes from the same fresh snapshot, while
            // retaining the row identity originally selected by the user.
            var original = snapshot.Revision(index);
            using var latest = await LibrarySnapshot.CreateAsync(target.Path);
            int row = latest.Projects.ToList().FindIndex(item => item.Uuid == entry.Uuid);
            var token = row < 0 ? default : latest.Revision(row);
            if (token.Row != original.Row)
                throw new IOException(Local("项目已替换，请重新打开项目库。", "Project replaced. Reopen the library."));
            entry = latest.Projects[row];
            target.Verify();
            var session = Guid.NewGuid();
            await LeaseRequest(target, token, session, "acquire");
            string backup;
            try
            {
                var prepared = await LibraryLease.PrepareAsync(async () =>
                {
                    string file = await target.BackupAsync(Path.Combine(WorkspaceState, "library-backups"));
                    return (file, data: await Task.Run(() => latest.ReadProject(row)));
                }, () => LeaseRequest(target, token, session, "renew"), TimeSpan.FromSeconds(20));
                backup = prepared.file;
                var data = prepared.data;
                target.Verify();
                await LeaseRequest(target, token, session, "renew");
                Begin(EditorSession.RestoreOve(data));
            }
            catch
            {
                await ReleaseWriter(target, token, session);
                throw;
            }
            StartWriter(entry, token, session);
            status.Text += $" · {backup}";
        }
        catch (LibraryBusy error)
        {
            status.Text = error.Message;
            contention.Content = WriterChoices(
                () => { if (library == snapshot) opening = OpenLive(snapshot, target, index); },
                () => { if (library == snapshot) opening = OpenEntry(snapshot, index); });
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private Avalonia.Controls.StackPanel WriterChoices(Action retry, Action copy) => Row(
        ActionButton(Labels.Translate("manager.lease.retry", Local("重试", "Retry")), retry),
        ActionButton(Labels.Translate("manager.lease.copy", Local("打开独立副本", "Open independent copy")), copy));

    private void StartWriter(LibraryEntry entry, LibraryRevision token, Guid session)
    {
        writerSession = session;
        nextHeartbeat = Environment.TickCount64 + 20_000;
        liveRevision = token;
        Title = Labels.WindowTitle + Local(" · 项目库自动保存 · ", " · Library autosave · ") + entry.Name;
        status.Text = Local("已开启项目库自动保存", "Library autosave enabled") + $" · {entry.Name}";
    }

    private void DetachLibrary()
    {
        if (writerSession != Guid.Empty)
        {
            var session = writerSession;
            writerSession = Guid.Empty;
            var revision = liveRevision;
            var target = targetLibrary!;
            // Closing is synchronous in the desktop lifetime. Keep the pinned
            // target alive until the bounded helper has finished its release.
            Task.Run(() => ReleaseWriter(target, revision, session)).GetAwaiter().GetResult();
        }
        if (!windowClosed) Title = Labels.WindowTitle;
    }

    // Coalesce saves while allowing edits to continue. Ctrl+S and Close wait
    // for any older commit, then send the latest checkpoint if still dirty.
    private async Task<bool> SaveLive(bool automatic = false)
    {
        if (pendingCommit is { IsCompleted: false } previous && !await previous) return false;
        if (!HasWriterLease) return false;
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
