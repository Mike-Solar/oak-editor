using Quercus;

internal sealed partial class Workspace
{
    private static string LastLibrary => Path.Combine(DataDirectory(), "oak-nativeaot", "last-library");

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

    internal async Task RestoreLibrary()
    {
        if (picking || document != null) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            try
            {
                if (File.Exists(LastLibrary) && await TryLoad(File.ReadAllText(LastLibrary))) return;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException)
            { status.Text = error.Message; }
            var start = new System.Diagnostics.ProcessStartInfo(Environment.ProcessPath!)
                { RedirectStandardOutput = true, UseShellExecute = false, CreateNoWindow = true };
            if (Path.GetFileNameWithoutExtension(start.FileName) == "dotnet")
                start.ArgumentList.Add(Environment.GetCommandLineArgs()[0]);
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
            if (await TryLoad(file)) return;
            if (encoded[0] == 'D' && Environment.GetEnvironmentVariable("QUERCUS_CONFIG_DIR") == null &&
                Path.GetFileName(file) == "library.db" && Path.GetFileName(Path.GetDirectoryName(file)) == "quercus")
                await TryLoad(Path.Combine(Path.GetDirectoryName(file)!, "..", "oak", "library.db"));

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
