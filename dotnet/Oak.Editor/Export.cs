using Avalonia.Controls;
using Avalonia.Platform.Storage;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Dictionary<Button, CancellationTokenSource> exports = [];
    private readonly StackPanel exportRows = new() { Spacing = 3 };
    private readonly ScrollViewer exportPanel = new() { MaxHeight = 150, IsVisible = false };

    private static bool IsExport(Operation op) =>
        op is Operation.Video or Operation.CleanVideo or Operation.ProRes or Operation.Wave;

    private static (ExportPreset Preset, bool Captions, string Title) Profile(Operation op) => op switch
    {
        Operation.Video => (ExportPreset.H264, true, Labels.VideoExport),
        Operation.CleanVideo => (ExportPreset.H264, false, Labels.CleanExport),
        Operation.ProRes => (ExportPreset.ProRes, true, Labels.ProResExport),
        Operation.Wave => (ExportPreset.Wave, false, Labels.WaveExport),
        _ => throw new ArgumentOutOfRangeException(nameof(op))
    };

    private async Task<string?> ChooseExport(Operation operation)
    {
        var (preset, _, title) = Profile(operation);
        string ext = EditorSession.ExportExtension(preset)[1..];
        using var file = await StorageProvider.SaveFilePickerAsync(new()
        {
            Title = title, DefaultExtension = ext,
            FileTypeChoices = [new FilePickerFileType(title) { Patterns = [$"*.{ext}"] }]
        });
        if (file == null) return null;
        return file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
    }

    private Task Export(ulong sequence, string path, Operation operation)
    {
        var (preset, captions, _) = Profile(operation);
        return Export(sequence, path, preset, captions, null);
    }

    private async Task Export(ulong sequence, string path, ExportPreset preset, bool burnCaptions, VideoQuality? quality)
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
            var work = document.ExportAsync(sequence, path, preset, progress, cancel.Token,
                burnCaptions: burnCaptions, quality: quality);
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
