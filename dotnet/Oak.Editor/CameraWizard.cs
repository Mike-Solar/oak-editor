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
            var file = new TextBlock
            {
                Text = $"{i + 1}. {Path.GetFileName(items[i].Path)}",
                TextTrimming = TextTrimming.CharacterEllipsis,
                VerticalAlignment = VerticalAlignment.Center
            };
            ToolTip.SetTip(file, items[i].Path);
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 12 };
            Grid.SetColumn(offset, 1);
            row.Children.Add(file);
            row.Children.Add(offset);
            files.Children.Add(row);
        }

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
            foreach (var view in offsetViews) view.Text = "…";
            int mode = sync.SelectedIndex;
            if (mode is < 0 or > 2)
            {
                foreach (var view in offsetViews) view.Text = "—";
                if (ReferenceEquals(pending, request)) pending = null;
                request.Dispose();
                return;
            }
            try
            {
                var computed = await CameraOffsets(items, mode, token);
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                if (computed.Length != items.Length || computed.Any(value => !double.IsFinite(value)))
                    throw new InvalidOperationException(Local("无法计算有效的同步偏移。",
                        "Could not calculate valid sync offsets."));
                for (int i = 0; i < items.Length; i++)
                    offsetViews[i].Text = Seconds(computed[i]);
                offsets = computed;
                create.IsEnabled = true;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                if (closed || requestVersion != version || token.IsCancellationRequested) return;
                offsets = null;
                foreach (var view in offsetViews) view.Text = "—";
                error.Text = ex.Message;
            }
            finally
            {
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
