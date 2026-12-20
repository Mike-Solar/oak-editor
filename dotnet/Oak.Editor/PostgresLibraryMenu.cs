using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Never persist or echo a connection string. PostgreSQL credentials live
    // only in this process and private stdin channels to its child workers.
    private void ConnectPostgres()
    {
        if (picking || document != null) return;
        var password = new TextBox { Tag = "pg-password", PasswordChar = '●' };
        var address = new TextBox { Tag = "pg-address", Text = preferences.PostgresBookmark, PasswordChar = '●', PlaceholderText = "postgresql://user@host/database" };
        var destination = new TextBlock { Tag = "pg-destination", TextWrapping = TextWrapping.Wrap };
        void UpdateDestination()
        {
            try { destination.Text = PostgresLibrary.Parse(address.Text ?? "").Destination; }
            catch (ArgumentException) { destination.Text = Local("请输入有效的项目库地址", "Enter a valid library address"); }
        }
        UpdateDestination();
        address.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            // A password entered for one server must not follow an edit
            // to the destination, even before a queued TextChanged event.
            password.Text = "";
            UpdateDestination();
        };
        var connect = new Button { Content = Local("连接", "Connect"), IsDefault = true };
        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Local(
            "仅连接可信的 Quercus 项目库。需通过 TLS 证书和主机名验证。连接时可能初始化或升级表结构。本次输入不会保存。",
            "Use a trusted Quercus library with a verified TLS certificate. Connecting may initialize or migrate tables. Input here is not saved.") };
        var dialog = new Window { Title = "PostgreSQL", Width = 510, MaxHeight = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new Thickness(18), Children = {
                Field(Local("项目库地址", "Library address"), address), destination,
                Field(Local("密码（可选）", "Password (optional)"), password), message, Row(connect, cancel) } } } };
        cancel.Click += (_, _) => dialog.Close();
        connect.Click += (_, _) =>
        {
            try
            {
                var target = new LibraryTarget(string.IsNullOrEmpty(password.Text)
                    ? PostgresLibrary.Parse(address.Text ?? "")
                    : PostgresLibrary.WithPassword(address.Text ?? "", password.Text));
                password.Text = "";
                address.Text = "";
                dialog.Close();
                opening = ConnectRemote(target);
            }
            catch (ArgumentException) { message.Text = Local("请检查 PostgreSQL 地址和连接选项。", "Check the PostgreSQL address and options."); }
        };
        _ = dialog.ShowDialog(this);
        if (string.IsNullOrEmpty(address.Text)) address.Focus(); else password.Focus();
    }

    private async Task ConnectRemote(LibraryTarget target)
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try { await RefreshRemote(target); }
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            if (targetLibrary != target) target.Dispose();
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    // A private response file avoids Base64 expansion of large projects.
    // Only the worker talks to the server. Its process deadline applies to
    // stalled DNS, connection establishment and reads as well as writes.
    private async Task<T> RemoteRead<T>(LibraryTarget target, string action, string uuid, Func<BinaryReader, T> read)
    {
        var dir = Directory.CreateTempSubdirectory("oak-pg-");
        try
        {
            string response = Path.Combine(dir.FullName, "result");
            await ApplyRow(target, action, uuid, null, response, null);
            return await Task.Run(() =>
            {
                using var reader = new BinaryReader(File.OpenRead(response));
                return read(reader);
            });
        }
        finally { dir.Delete(true); }
    }

    // Keep the private OVE even if a concurrent edit invalidates the
    // delete. The database compares the revision under the same row lock.
    private static void BackupRemote(string path, LibraryRevision revision, string backup)
    {
        string uuid = revision.Uuid;
        if (EditorSession.ReadLibraryRevision(path, uuid) != revision) throw new IOException("Project changed");
        using var project = EditorSession.OpenLibraryProject(path, uuid);
        var data = project.CaptureOve();
        var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        using (var output = new FileStream(backup, options))
        {
            output.Write(data);
            output.Flush(flushToDisk: true);
        }
    }

    private static void WriteRemoteResult(string path, string action, string key, string response)
    {
        if (action == "export")
        {
            EditorSession.ExportLibraryEntry(path, key, response);
            Console.Write("0");
            return;
        }
        using var output = new BinaryWriter(File.Open(response, FileMode.CreateNew, FileAccess.Write, FileShare.None));
        if (action == "details")
        {
            var info = EditorSession.ReadLibraryDetails(path, key);
            output.Write(info.ModifiedSeconds);
            output.Write(info.DurationMilliseconds);
            output.Write(info.Tracks);
            output.Write(info.Clips);
            output.Write(info.Footage);
        }
        else if (action == "list")
        {
            var rows = EditorSession.ListLibraryRows(path);
            output.Write(rows.Count);
            foreach (var (entry, modified) in rows)
            {
                output.Write(entry.Uuid);
                output.Write(entry.Name);
                output.Write(modified ?? -1);
            }
        }
        else
        {
            var revision = EditorSession.ReadLibraryRevision(path, key);
            output.Write(revision.Row);
            output.Write(revision.Sequence);
            if (action == "read")
            {
                using var project = EditorSession.OpenLibraryProject(path, key);
                var data = project.CaptureOve();
                if (revision != EditorSession.ReadLibraryRevision(path, key)) throw new IOException("Project changed");
                output.Write(data);
            }
        }
        Console.Write("0");
    }

    private async Task RefreshRemote(LibraryTarget target)
    {
        status.Text = Labels.Reading;
        var list = await RemoteRead(target, "list", "", r =>
            Enumerable.Range(0, r.ReadInt32()).Select(_ => (new LibraryEntry(r.ReadString(), r.ReadString()), r.ReadInt64())).ToList());
        ReleaseLibrary();
        if (targetLibrary != target) targetLibrary?.Dispose();
        targetLibrary = target;
        BeginProjectHub(LibraryHeader(target.Path), target.Path);
        AddProjectHubAccessory(ActionButton(Local("刷新项目库", "Refresh library"), () => opening = ConnectRemote(target)));
        foreach (var (entry, modified) in list)
        {
            var button = ActionButton(entry.Name, () => opening = OpenRemote(target, entry, true));
            button.ContextMenu = LibraryMenu(button, target, entry);
            AddProjectHubRow(button, entry, modified);
        }
        CompleteProjectHub();
        status.Text = list.Count == 0 ? Labels.Empty : string.Empty;
    }

    private async Task OpenRemote(LibraryTarget target, LibraryEntry entry, bool live, long? row = null)
    {
        if (picking || document != null || target != targetLibrary) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        contention.Content = null;
        Guid session = Guid.NewGuid();
        LibraryRevision head = default;
        bool acquired = false;
        try
        {
            LibraryRevision Revision(BinaryReader r) => new(entry.Uuid, r.ReadInt64(), r.ReadInt64());
            if (live)
            {
                head = await RemoteRead(target, "head", entry.Uuid, Revision);
                if (row.HasValue && row != head.Row) throw new IOException(Local("项目已替换", "Project replaced"));
                await LeaseRequest(target, head, session, "acquire");
                acquired = true;
            }
            async Task<byte[]> Read()
            {
                var (version, bytes) = await RemoteRead(target, "read", entry.Uuid, r =>
                    (Revision(r), r.ReadBytes(checked((int)(r.BaseStream.Length - r.BaseStream.Position)))));
                if (!live) return bytes;
                if (version != head) throw new IOException(Local("项目已变化", "Project changed"));
                string folder = Path.Combine(WorkspaceState, "library-backups");
                Directory.CreateDirectory(folder);
                var options = new FileStreamOptions { Access = FileAccess.Write, Mode = FileMode.CreateNew };
                if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
                await using (var backup = new FileStream(Path.Combine(folder, Guid.NewGuid().ToString("N") + ".ove"), options))
                    await backup.WriteAsync(bytes);
                return bytes;
            }
            var data = live ? await LibraryLease.PrepareAsync(Read,
                () => LeaseRequest(target, head, session, "renew"), TimeSpan.FromSeconds(20)) : await Read();
            if (live) await LeaseRequest(target, head, session, "renew");
            Begin(EditorSession.RestoreOve(data));
            if (!live) return;
            StartWriter(entry, head, session);
            acquired = false;
        }
        catch (LibraryBusy error)
        {
            status.Text = error.Message;
            contention.Content = WriterChoices(
                () => opening = OpenRemote(target, entry, true, head.Row),
                () => opening = OpenRemote(target, entry, false));
        }
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            if (acquired) await ReleaseWriter(target, head, session);
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }
}
