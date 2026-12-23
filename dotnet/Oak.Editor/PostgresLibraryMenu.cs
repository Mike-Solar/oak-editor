using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    // Only the password-free address may be written to preferences.
    private void ConnectPostgres()
    {
        if (picking || document != null) return;
        var password = new TextBox { Tag = "pg-password", PasswordChar = '●' };
        var address = new TextBox { Tag = "pg-address", Text = preferences.PostgresBookmark, PlaceholderText = "postgresql://user@host/database" };
        var remember = new CheckBox { Tag = "pg-remember", Content = Labels.Translate("ui.PostgresLibraryMenu.remember", "Remember address and password") };
        bool saved = false;
        Task loading = Task.CompletedTask;
        int revision = 0;
        var destination = new TextBlock { Tag = "pg-destination", TextWrapping = TextWrapping.Wrap };
        void UpdateDestination()
        {
            try { destination.Text = PostgresLibrary.Parse(address.Text ?? "").Destination; }
            catch (ArgumentException) { destination.Text = Labels.Translate("ui.PostgresLibraryMenu.enter_a_valid_library_address", "Enter a valid library address"); }
        }
        UpdateDestination();
        var connect = new Button { Content = Labels.Translate("ui.PostgresLibraryMenu.connect", "Connect"), IsDefault = true };
        var cancel = new Button { Content = Labels.Translate("ui.CameraWizard.cancel", "Cancel"), IsCancel = true };
        string hint = Labels.Translate("ui.PostgresLibraryMenu.connection_hint", "TLS is preferred. Add ?sslmode=verify-full to verify the server. Connecting may initialize tables.");
        var message = new TextBlock { TextWrapping = TextWrapping.Wrap, Text = hint };
        bool warned = false;
        address.PropertyChanged += (_, change) =>
        {
            if (change.Property != TextBox.TextProperty) return;
            // A password entered for one server must not follow an edit
            // to the destination, even before a queued TextChanged event.
            revision++;
            saved = false;
            remember.IsChecked = false;
            password.Text = "";
            var split = PostgresLibrary.SplitPassword(address.Text ?? "");
            if (split.Password != null)
            {
                address.Text = split.Address;
                password.Text = split.Password;
                return;
            }
            UpdateDestination();
            warned = false;
            message.Text = hint;
            connect.Content = Labels.Translate("ui.PostgresLibraryMenu.connect", "Connect");
        };
        var dialog = new Window { Title = "PostgreSQL", Width = 510, MaxHeight = 560, SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer { Content = new StackPanel { Spacing = 12, Margin = new Thickness(18), Children = {
                Field(Labels.Translate("ui.PostgresLibraryMenu.library_address", "Library address"), address), destination,
                Field(Labels.Translate("ui.PostgresLibraryMenu.password_optional", "Password (optional)"), password), remember, message, Row(connect, cancel) } } } };
        async Task RestorePassword()
        {
            if (App.Smoke || saved || !string.IsNullOrEmpty(password.Text) || string.IsNullOrEmpty(address.Text)) return;
            int current = ++revision;
            try
            {
                string? secret = await PostgresPasswords.Read(address.Text);
                if (current != revision || !dialog.IsVisible || string.IsNullOrEmpty(secret) || !string.IsNullOrEmpty(password.Text)) return;
                password.Text = secret;
                saved = true;
                remember.IsChecked = true;
            }
            catch (ArgumentException) { } // Incomplete address or missing username.
            catch (Exception) { } // A locked or missing keyring must not prevent manual entry.
        }
        address.LostFocus += (_, _) => loading = RestorePassword();
        cancel.Click += (_, _) => dialog.Close();
        var lookup = new CancellationTokenSource();
        dialog.Closed += (_, _) => { lookup.Cancel(); lookup.Dispose(); };
        connect.Click += (_, _) => opening = TryConnect();
        async Task TryConnect()
        {
            await loading;
            if (!dialog.IsVisible || !connect.IsEnabled) return;
            PostgresLibrary connection;
            try
            {
                connection = string.IsNullOrEmpty(password.Text)
                    ? PostgresLibrary.Parse(address.Text ?? "")
                    : PostgresLibrary.WithPassword(address.Text ?? "", password.Text);
                connect.IsEnabled = address.IsEnabled = password.IsEnabled = false;
                if (!warned && await connection.NeedsWarningAsync(lookup.Token))
                {
                    if (!dialog.IsVisible) return;
                    warned = true;
                    message.Text = Labels.Translate("ui.PostgresLibraryMenu.public_warning", "This server is outside the local network. Its TLS certificate will not be verified. Your password and project data may be exposed.");
                    connect.Content = Labels.Translate("ui.PostgresLibraryMenu.continue", "Connect anyway");
                    return;
                }
            }
            catch (OperationCanceledException) when (!dialog.IsVisible) { return; }
            catch (Exception error) when (error is ArgumentException or System.Net.Sockets.SocketException)
            {
                message.Text = Labels.Translate("ui.PostgresLibraryMenu.check_the_postgresql_address_and_options", "Check the PostgreSQL address and options.");
                return;
            }
            finally { connect.IsEnabled = address.IsEnabled = password.IsEnabled = true; }
            if (!dialog.IsVisible) return;
            var bookmark = address.Text ?? "";
            var secret = password.Text ?? "";
            bool store = remember.IsChecked == true;
            bool forget = saved && !store;
            password.Text = "";
            address.Text = "";
            dialog.Close();
            var target = new LibraryTarget(connection);
            await ConnectRemote(target);
            if (targetLibrary != target || App.Smoke || (!store && !forget)) return;
            try
            {
                if (forget || (store && (secret.Length != 0 || saved)))
                    await PostgresPasswords.Save(bookmark, forget ? "" : secret);
                if (store)
                {
                    var next = preferences with { PostgresBookmark = bookmark };
                    next.Save(SettingsFile);
                    preferences = App.Defaults = next;
                }
            }
            catch (Exception)
            {
                status.Text = Labels.Translate("ui.PostgresLibraryMenu.store_failed", "Connected, but the saved login could not be updated. Check the system keyring.");
            }
        }
        _ = dialog.ShowDialog(this);
        loading = RestorePassword();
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
        AddProjectHubAccessory(ActionButton(Labels.Translate("ui.PostgresLibraryMenu.refresh_library", "Refresh library"), () => opening = ConnectRemote(target)));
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
                if (row.HasValue && row != head.Row) throw new IOException(Labels.Translate("ui.PostgresLibraryMenu.project_replaced", "Project replaced"));
                await LeaseRequest(target, head, session, "acquire");
                acquired = true;
            }
            async Task<byte[]> Read()
            {
                var (version, bytes) = await RemoteRead(target, "read", entry.Uuid, r =>
                    (Revision(r), r.ReadBytes(checked((int)(r.BaseStream.Length - r.BaseStream.Position)))));
                if (!live) return bytes;
                if (version != head) throw new IOException(Labels.Translate("ui.PostgresLibraryMenu.project_changed", "Project changed"));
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
