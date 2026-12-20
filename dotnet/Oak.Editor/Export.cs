using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Dictionary<Button, CancellationTokenSource> exports = [];
    private readonly StackPanel exportRows = new() { Spacing = 3 };
    private readonly ScrollViewer exportPanel = new() { MaxHeight = 150, IsVisible = false };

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
        string name = Path.GetFileName(path);
        var row = ActionButton($"{Labels.CancelExport} · {name}", cancel.Cancel);
        ToolTip.SetTip(row, path);
        row.Click += (_, _) =>
        {
            row.IsEnabled = false;
            row.Content = $"{Labels.ExportStopping} · {name}";
        };
        if (exports.Count > 0) row.Content = $"{Labels.ExportWaiting} · {name} · {Labels.CancelExport}";
        try
        {
            var progress = new Progress<double>(value =>
            {
                if (!windowClosed && exports.ContainsKey(row) && !cancel.IsCancellationRequested)
                    row.Content = $"{Labels.CancelExport} · {name} · {value:P0}";
            });
            var preset = operation == Operation.Wave ? ExportPreset.Wave : ExportPreset.H264;
            var work = document.ExportAsync(sequence, path, preset, progress, cancel.Token, burnCaptions: operation == Operation.Video);
            exports.Add(row, cancel);
            exportRows.Children.Add(row);
            exportPanel.IsVisible = true;
            await work;
            if (!windowClosed) status.Text = $"{Labels.Exported}   {path}";
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = $"{Labels.Cancelled}   {path}"; }
        catch (Exception error)
        {
            if (windowClosed) return;
            status.Text = $"{name} · {error.Message}";
            if (exports.ContainsKey(row))
            {
                Button notice = null!;
                notice = ActionButton($"×   {status.Text}", () =>
                {
                    exportRows.Children.Remove(notice);
                    exportPanel.IsVisible = exportRows.Children.Count > 0;
                });
                ToolTip.SetTip(notice, status.Text);
                exportRows.Children.Add(notice);
            }
        }
        finally
        {
            exports.Remove(row);
            if (!windowClosed)
            {
                exportRows.Children.Remove(row);
                exportPanel.IsVisible = exportRows.Children.Count > 0;
            }
        }
    }
}
