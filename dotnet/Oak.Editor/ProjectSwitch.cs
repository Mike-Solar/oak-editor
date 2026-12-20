using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Layout;
using Quercus;
using Oak.Application;

internal sealed partial class Workspace
{
    private readonly StackPanel recoveries = new() { Spacing = 6 };

    private void RefreshRecoveries() => Try(() =>
    {
        recoveries.Children.Clear();
        string FormatSize(long bytes)
        {
            string[] units = ["B", "KiB", "MiB", "GiB"];
            double value = bytes;
            var unit = 0;
            while (value >= 1024 && unit < units.Length - 1) { value /= 1024; unit++; }
            return $"{value.ToString(unit == 0 ? "0" : "0.#")} {units[unit]}";
        }
        var items = new List<(Guid Id, DateTime Modified, long Size)>();
        foreach (var id in RecoveryJournal.Find(recovery))
        {
            try
            {
                var info = new FileInfo(Path.Combine(recovery, $"oak-recovery-{id:N}.ove"));
                if (info.Exists) items.Add((id, info.LastWriteTimeUtc, info.Length));
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
        }
        foreach (var (id, modified, size) in items.OrderByDescending(item => item.Modified).ThenByDescending(item => item.Id))
        {
            var when = modified.ToLocalTime().ToString(Local("yyyy-MM-dd HH:mm", "MMM d, yyyy HH:mm"));
            var button = ActionButton($"{when}   {FormatSize(size)}",
                () => Begin(RecoveryJournal.Recover(recovery, id)));
            ToolTip.SetTip(button, $"{Labels.Recover} · {when}");
            button.Tag = id.ToString("N");
            button.FontSize = 11;
            recoveries.Children.Add(button);
        }
        recoverySection.IsVisible = items.Count != 0;
    });

    private string? openedOve;
    private string? RevertPath => document?.SavedPath ?? openedOve;
    private readonly MenuItem revertItem;
    private bool switching;

    // The native undo stack is process-wide. Decode first, but don't construct
    // the next ProjectDocument until Closed has disposed the previous one.
    private async void SwitchProject(bool revert)
    {
        if (switching || picking || document == null || windowClosed ||
            Application.Current?.ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop) return;
        if (exports.Count != 0) { status.Text = Labels.ExportBusy; return; }
        if (proxyCancel != null) { status.Text = Labels.CancelProxy; return; }
        var path = revert ? RevertPath : null;
        if (revert && path == null) return;
        switching = true;
        Workspace? next = null;
        EditorSession? pending = null;
        try
        {
            EnsureApplied();
            if (HasWriterLease)
            {
                sequenceViewer.EndOverlay();
                if (!await FinishLibraryEdits()) return;
            }
            if (revert || document.Dirty)
            {
                var prompt = new Window { Title = revert ? Local("还原项目", "Revert project") : Local("关闭项目", "Close project"),
                    Width = 440, SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner };
                var cancel = ActionButton(Local("取消", "Cancel"), () => prompt.Close(false));
                cancel.IsCancel = true;
                cancel.IsDefault = true;
                var proceed = ActionButton(prompt.Title!, () => prompt.Close(true));
                prompt.Content = new StackPanel { Margin = new Thickness(16), Spacing = 12, Children = {
                    new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = revert
                        ? Local("重新读取磁盘上的项目？当前编辑不会写回文件。", "Reload from disk without saving current edits?") + "\n" + path
                        : Local("关闭项目并返回项目管理器？未保存的修改仅保留在恢复副本中。",
                            "Close and return to the project manager? Unsaved edits will only remain in recovery.") },
                    new StackPanel { Orientation = Orientation.Horizontal, Spacing = 8, Children = { cancel, proceed } }
                }};
                if (!await prompt.ShowDialog<bool>(this) || windowClosed) return;
            }
            if (picking || exports.Count != 0 || proxyCancel != null) return;
            transport.Stop();
            sequenceViewer.EndOverlay();
            if (EditorSession.OpenFxEnabled && document.PreviewPending)
            {
                status.Text = Local("请等待预览完成后重试", "Wait for preview to finish and retry");
                return;
            }
            pending = path == null ? null : EditorSession.RestoreOve(File.ReadAllBytes(path));
            picking = true;
            menu.IsEnabled = shellBody.IsEnabled = false;
            try
            {
                transport.Dispose();
                await transport.Drained.WaitAsync(TimeSpan.FromSeconds(5));
            }
            finally
            {
                picking = false;
                menu.IsEnabled = shellBody.IsEnabled = true;
            }
            if (windowClosed) return;
            document.Flush();
            next = new Workspace { Width = Width, Height = Height, Position = Position,
                WindowState = WindowState, ExtensionManifest = ExtensionManifest, AllowEdits = AllowEdits };
            next.Show();
            Close();
            if (!windowClosed) { next.Close(); return; }
            App.Adopt(next, desktop);
            next.RefreshRecoveries();
            next.shellBody.IsEnabled = next.menu.IsEnabled = false;
            if (!StopClients()) throw new InvalidOperationException("Project shutdown failed");
            EditorSession.ResetColorConfig();
            next.shellBody.IsEnabled = next.menu.IsEnabled = true;
            if (pending != null)
            {
                next.openedOve = path;
                var loaded = pending;
                pending = null;
                next.Begin(loaded);
            }
            else if (!App.Smoke) await next.RestoreLibrary();
        }
        catch (Exception error)
        {
            (windowClosed && next != null ? next : this).status.Text = error.Message;
        }
        finally { pending?.Dispose(); switching = false; }
    }
}
