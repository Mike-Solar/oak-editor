using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private CancellationTokenSource? encoding;
    private readonly Button cancelExport;

    private async Task<string?> ChooseExport(Operation operation)
    {
        bool video = operation != Operation.Wave;
        string ext = video ? "mp4" : "wav";
        string title = operation switch
        {
            Operation.Video => Labels.VideoExport,
            Operation.CleanVideo => Labels.CleanExport,
            Operation.Wave => Labels.WaveExport,
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, DefaultExtension = ext,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [$"*.{ext}"] }]
        });
        if (file == null) return null;
        return file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    private async Task Export(ulong sequence, string path, Operation operation)
    {
        using var cancel = new CancellationTokenSource();
        encoding = cancel;
        cancelExport.Content = Labels.CancelExport;
        cancelExport.IsVisible = true;
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (encoding == cancel && !windowClosed)
                    cancelExport.Content = $"{Labels.CancelExport} · {Path.GetFileName(path)} · {value:P0}";
            });
            var preset = operation == Operation.Wave ? ExportPreset.Wave : ExportPreset.H264;
            await document.ExportAsync(sequence, path, preset, progress, cancel.Token, burnCaptions: operation == Operation.Video);
            if (!windowClosed) status.Text = $"{Labels.Exported}   {path}";
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = Labels.Cancelled; }
        catch (Exception error) { if (!windowClosed) status.Text = error.Message; }
        finally
        {
            encoding = null;
            if (!windowClosed) cancelExport.IsVisible = false;
        }
    }
}
