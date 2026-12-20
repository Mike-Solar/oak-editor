using Quercus;

internal sealed partial class Workspace
{
    private static string LastLibrary => Path.Combine(WorkspaceState, "last-library");

    private static void RememberLibrary(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(LastLibrary)!);
        string temporary = LastLibrary + "." + Guid.NewGuid().ToString("N");
        try
        {
            File.WriteAllText(temporary, Path.GetFullPath(path));
            File.Move(temporary, LastLibrary, true);
        }
        finally { File.Delete(temporary); }
    }

    internal Task StartProject(string[]? args)
    {
        if (args is ["--open-ove", var path])
        {
            Try(() => OpenRecent(path));
            return Task.CompletedTask;
        }
        if (args is ["--new-project" or "--open-project" or "--open-library"])
        {
            Try(() => ProjectCommand(args[0]));
            return Task.CompletedTask;
        }
        return RestoreLibrary();
    }

    private Action<System.Diagnostics.ProcessStartInfo> launchProject = start =>
    {
        using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
    };

    private void ProjectCommand(string command)
    {
        if (document == null)
        {
            if (command == "--new-project") Begin(EditorSession.Create());
            else Pick(command == "--open-project" ? Operation.Open : Operation.Library);
            return;
        }
        // Undo and GPU lifetime are process-wide. Keep each project isolated.
        var start = EditorProcess();
        if (App.SdrPreview) start.ArgumentList.Add("--sdr-preview");
        start.ArgumentList.Add(command);
        launchProject(start);
    }

    private static System.Diagnostics.ProcessStartInfo EditorProcess()
    {
        var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
            { UseShellExecute = false, CreateNoWindow = true };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
        return start;
    }

    internal async Task RestoreLibrary(bool useDefault = false)
    {
        if (picking || document != null) return;
        // The explicit default command must always reach the local SQLite
        // database, even when a remote server is unavailable.
        if (!useDefault && preferences.StartWithPostgres)
        {
            ConnectPostgres();
            return;
        }
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (useDefault)
            {
                // An explicit reset ignores both the last picker choice and
                // Rust's SqlitePath override. Leave engine preferences intact.
                string fileName = Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") is { Length: > 0 } root
                    ? Path.Combine(root, "library.db") : Oak.Application.OakPaths.Current.Library;
                if (!Path.IsPathFullyQualified(fileName)) throw new IOException(Labels.LocalOnly);
                if (!File.Exists(fileName)) await Task.Run(() => EditorSession.CreateEmptyLibrary(fileName));
                await LoadLibrary(fileName);
                return;
            }
            try
            {
                if (File.Exists(LastLibrary) && await TryLoad(Oak.Application.OakPaths.Current.ResolveRemembered(File.ReadAllText(LastLibrary)))) return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { status.Text = error.Message; }
            var start = EditorProcess();
            start.RedirectStandardOutput = true;
            start.ArgumentList.Add("--sqlite-location");
            using var process = System.Diagnostics.Process.Start(start) ?? throw new IOException(Labels.NoData);
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            string encoded;
            try
            {
                encoded = await process.StandardOutput.ReadToEndAsync(timeout.Token);
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited) process.Kill();
                return;
            }
            if (process.ExitCode != 0 || encoded.Length == 0) return;
            string file = System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded[1..]));
            if (encoded[0] == 'D' && Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") == null &&
                await TryLoad(Oak.Application.OakPaths.Current.Library)) return;
            await TryLoad(file);

            async Task<bool> TryLoad(string path)
            {
                if (!Path.IsPathFullyQualified(path) || !File.Exists(path)) return false;
                try { await LoadLibrary(Path.GetFullPath(path), remember: false); return true; }
                catch (Exception error) { status.Text = error.Message; return false; }
            }
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }
}
