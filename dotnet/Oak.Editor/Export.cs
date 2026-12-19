using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private CancellationTokenSource? encoding;
    private readonly Button cancelExport;

    private async Task<string?> ChooseExport(Operation operation)
    {
        bool video = operation == Operation.Video;
        string ext = video ? "mp4" : "wav";
        string title = video ? Labels.VideoExport : Labels.WaveExport;
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, DefaultExtension = ext,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [$"*.{ext}"] }]
        });
        if (file == null) return null;
        return file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    private async Task Export(ulong sequence, string path, bool video)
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
            await document.ExportAsync(sequence, path, video ? ExportPreset.H264 : ExportPreset.Wave, progress, cancel.Token);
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
