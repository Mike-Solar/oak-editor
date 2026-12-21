using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private async Task<(string Name, double[] Offsets)?> CameraWizard(Footage[] items, string suggested)
    {
        var name = new TextBox { Text = suggested };
        var sync = new ComboBox
        {
            ItemsSource = new[]
            {
                Local("起点", "Start"),
                Local("音频波形", "Audio waveform"),
                Local("时间码", "Timecode")
            },
            SelectedIndex = 0
        };

        var offsetViews = new TextBlock[items.Length];
        var statusViews = new TextBlock[items.Length];
        var files = new StackPanel { Spacing = 4 };
        for (int i = 0; i < items.Length; i++)
        {
            var offset = new TextBlock
            {
                Text = "—",
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center
            };
            offsetViews[i] = offset;
            var status = new TextBlock
            {
                Text = Local("等待", "Waiting"),
                HorizontalAlignment = HorizontalAlignment.Right,
                VerticalAlignment = VerticalAlignment.Center,
                Opacity = 0.75
            };
            statusViews[i] = status;
            var file = new TextBlock
            {
                Text = $"{i + 1}. {Path.GetFileName(items[i].Path)}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(file, items[i].Path);
            var row = new Grid { ColumnDefinitions = new("*,Auto,Auto"), ColumnSpacing = 12 };
            Grid.SetColumn(status, 1);
            Grid.SetColumn(offset, 2);
            row.Children.Add(file);
            row.Children.Add(status);
            row.Children.Add(offset);
            files.Children.Add(row);
        }

        var progressText = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var progressBar = new ProgressBar
        {
            Minimum = 0,
            Maximum = Math.Max(1, items.Length),
            Value = 0,
            Height = 5
        };
        var cancelHint = new TextBlock { TextWrapping = TextWrapping.Wrap, Opacity = 0.75 };
        var progressPanel = new StackPanel
        {
            Spacing = 4,
            IsVisible = false,
            Children = { progressText, progressBar, cancelHint }
        };

        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var create = new Button { Content = Local("创建", "Create"), IsDefault = true, IsEnabled = false };
        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var dialog = new Window
        {
            Title = Labels.CreateCameras,
            Width = 520,
            SizeToContent = SizeToContent.Height,
            MinWidth = 360,
            MinHeight = 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 12,
                Children =
                {
                    Field(Local("名称", "Name"), name),
                    Field(Local("同步方式", "Sync method"), sync),
                    new TextBlock { Text = Local("素材与偏移（秒）", "Files and offsets (seconds)") },
                    new ScrollViewer
                    {
                        MaxHeight = 205,
                        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                        Content = files
                    },
                    progressPanel,
                    error,
                    Row(create, cancel)
                }
            }
        };

        var lifetime = new CancellationTokenSource();
        CancellationTokenSource? pending = null;
        double[]? offsets = null;
        int version = 0;
        bool closed = false;
        (string Name, double[] Offsets)? result = null;

        string Seconds(double value) =>
            value.ToString("+0.000;-0.000;0.000", CultureInfo.InvariantCulture) + Local(" 秒", " s");

        string RunningText(int mode, int done) =>
            mode == 1
                ? Local($"音频波形分析中：{done}/{items.Length}", $"Analyzing audio waveform: {done}/{items.Length}")
                : Local($"正在同步：{done}/{items.Length}", $"Syncing: {done}/{items.Length}");

        string DoneText(int mode) =>
            mode == 1
                ? Local("音频波形分析完成", "Audio waveform analysis complete")
                : Local("同步完成", "Sync complete");

        string CancelText(int mode) =>
            mode == 1
                ? Local("分析可能耗时较长，可点击“取消”或关闭窗口停止。",
                    "Analysis may take a while. Click Cancel or close the window to stop.")
                : Local("可点击“取消”或关闭窗口停止。", "Click Cancel or close the window to stop.");

        async void Recalculate()
        {
            if (closed) return;
            int requestVersion = ++version;
            pending?.Cancel();
            var request = CancellationTokenSource.CreateLinkedTokenSource(lifetime.Token);
            pending = request;
            var token = request.Token;
            offsets = null;
            create.IsEnabled = false;
            error.Text = "";
            progressPanel.IsVisible = false;
            for (int i = 0; i < items.Length; i++)
            {
                offsetViews[i].Text = "—";
                statusViews[i].Text = "";
            }
            int mode = sync.SelectedIndex;
            if (mode is < 0 or > 2)
            {
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
                return;
            }

            var states = new byte[items.Length];
            int completed = 0;
            bool active = true;
            for (int i = 0; i < items.Length; i++)
                statusViews[i].Text = Local("等待", "Waiting");
            progressBar.Maximum = Math.Max(1, items.Length);
            progressBar.Value = 0;
            progressText.Text = RunningText(mode, 0);
            cancelHint.Text = CancelText(mode);
            cancelHint.IsVisible = true;
            progressPanel.IsVisible = true;

            void ApplyProgress((int Index, bool Done) update)
            {
                if (!active || closed || requestVersion != version || token.IsCancellationRequested) return;
                int index = update.Index;
                if (index < 0 || index >= items.Length) return;
                if (update.Done)
                {
                    if (states[index] == 2) return;
                    states[index] = 2;
                    completed++;
                    statusViews[index].Text = Local("完成", "Done");
                    progressBar.Value = completed;
                    progressText.Text = RunningText(mode, completed);
                }
                else if (states[index] == 0)
                {
                    states[index] = 1;
                    statusViews[index].Text = Local("分析中", "Analyzing");
                }
            }

            var progress = new Progress<(int Index, bool Done)>(ApplyProgress);
            try
            {
                var computed = await CameraOffsets(items, mode, token, progress);
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                if (computed.Length != items.Length || computed.Any(value => !double.IsFinite(value)))
                    throw new InvalidOperationException(Local("无法计算有效的同步偏移。",
                        "Could not calculate valid sync offsets."));
                active = false;
                for (int i = 0; i < items.Length; i++)
                {
                    statusViews[i].Text = Local("完成", "Done");
                    offsetViews[i].Text = Seconds(computed[i]);
                }
                progressBar.Value = items.Length;
                progressText.Text = DoneText(mode);
                cancelHint.IsVisible = false;
                offsets = computed;
                create.IsEnabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                active = false;
            }
            catch (Exception ex)
            {
                active = false;
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                offsets = null;
                for (int i = 0; i < items.Length; i++)
                {
                    statusViews[i].Text = "";
                    offsetViews[i].Text = "—";
                }
                progressPanel.IsVisible = false;
                error.Text = ex.Message;
            }
            finally
            {
                active = false;
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
            }
        }

        sync.SelectionChanged += (_, _) => Recalculate();
        dialog.Opened += (_, _) =>
        {
            name.Focus();
            name.SelectAll();
            Recalculate();
        };
        dialog.Closed += (_, _) =>
        {
            closed = true;
            version++;
            lifetime.Cancel();
            pending?.Cancel();
        };
        create.Click += (_, _) =>
        {
            if (!create.IsEnabled || offsets is not { } calculated) return;
            var value = name.Text?.Trim();
            if (string.IsNullOrEmpty(value))
            {
                error.Text = Local("请输入名称。", "Enter a name.");
                name.Focus();
                return;
            }
            result = (value, calculated.ToArray());
            dialog.Close();
        };
        cancel.Click += (_, _) => dialog.Close();
        try
        {
            await dialog.ShowDialog(this);
            return result;
        }
        finally
        {
            closed = true;
            version++;
            lifetime.Cancel();
            lifetime.Dispose();
        }
    }
}
