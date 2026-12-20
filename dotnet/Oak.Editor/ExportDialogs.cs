using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly VideoQualityMode[] QualityModes =
    [
        VideoQualityMode.Crf,
        VideoQualityMode.Cqp,
        VideoQualityMode.Megabits,
        VideoQualityMode.Mebibytes,
    ];

    private void SequenceExportDialog()
    {
        if (selected is not { } seq)
        {
            status.Text = Labels.Select;
            return;
        }
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        ulong sequence = seq.Id;

        var format = new ComboBox
        {
            ItemsSource = new[] { "H.264", "ProRes", "WAV" },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Tag = "export-format",
            Name = "export-format",
        };
        AutomationProperties.SetName(format, Local("格式", "Format"));

        var captions = new CheckBox
        {
            Content = Local("烧录可见字幕", "Burn visible captions"),
            IsChecked = true,
            Tag = "export-captions",
            Name = "export-captions",
        };
        bool captionsWanted = true;
        captions.IsCheckedChanged += (_, _) =>
        {
            if (captions.IsEnabled) captionsWanted = captions.IsChecked == true;
        };

        var mode = new ComboBox
        {
            ItemsSource = new[]
            {
                Local("恒定质量（CRF）", "Constant Rate Factor (CRF)"),
                "CQP",
                Local("目标码率", "Target Bit Rate"),
                Local("目标文件大小", "Target File Size"),
            },
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Tag = "export-quality-mode",
            Name = "export-quality-mode",
        };
        AutomationProperties.SetName(mode, Local("质量模式", "Quality mode"));

        var value = new TextBox
        {
            Text = "18",
            Width = 140,
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = "export-quality-value",
            Name = "export-quality-value",
        };
        var qualityLabel = new TextBlock { Text = Local("CRF（0–51）", "CRF (0–51)") };
        AutomationProperties.SetName(value, qualityLabel.Text);
        var qualityField = new StackPanel { Spacing = 5, Children = { qualityLabel, value } };
        var qualityPanel = new StackPanel
        {
            Spacing = 8,
            Children = { Field(Local("质量模式", "Quality mode"), mode), qualityField },
        };

        string[] qualityValues = ["18", "18", "16", "700"];
        int qualityMode = 0;
        bool updating = false;
        void UpdateQualityLabel()
        {
            qualityLabel.Text = qualityMode switch
            {
                0 => Local("CRF（0–51）", "CRF (0–51)"),
                1 => Local("CQP（0–51）", "CQP (0–51)"),
                2 => Local("目标比特率 (Mbps)：", "Target Bit Rate (Mbps):"),
                _ => Local("目标文件大小 (MiB)：", "Target File Size (MiB):"),
            };
            AutomationProperties.SetName(value, qualityLabel.Text);
        }
        mode.SelectionChanged += (_, _) =>
        {
            if (updating) return;
            int next = mode.SelectedIndex;
            if (next < 0 || next >= QualityModes.Length || next == qualityMode) return;
            qualityValues[qualityMode] = value.Text ?? "";
            qualityMode = next;
            updating = true;
            value.Text = qualityValues[qualityMode];
            updating = false;
            UpdateQualityLabel();
        };
        value.TextChanged += (_, _) =>
        {
            if (!updating) qualityValues[qualityMode] = value.Text ?? "";
        };

        void UpdateFormat()
        {
            bool wave = format.SelectedIndex == 2;
            if (wave)
            {
                captions.IsEnabled = false;
                captions.IsChecked = false;
            }
            else
            {
                captions.IsEnabled = true;
                captions.IsChecked = captionsWanted;
            }
            bool h264 = format.SelectedIndex == 0;
            qualityPanel.IsVisible = h264;
            qualityPanel.IsEnabled = h264;
        }
        format.SelectionChanged += (_, _) => UpdateFormat();
        UpdateFormat();
        UpdateQualityLabel();

        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = Labels.Apply, IsDefault = true, Tag = "export-confirm" };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true, Tag = "export-cancel" };
        var dialog = new Window
        {
            Title = Local("导出序列", "Export sequence"),
            Width = 460,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new ScrollViewer
            {
                Content = new StackPanel
                {
                    Margin = new Thickness(16),
                    Spacing = 10,
                    Children =
                    {
                        Field(Local("格式", "Format"), format),
                        captions,
                        qualityPanel,
                        error,
                        Row(apply, cancel),
                    },
                },
            },
        };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            ExportPreset preset = format.SelectedIndex switch
            {
                0 => ExportPreset.H264,
                1 => ExportPreset.ProRes,
                2 => ExportPreset.Wave,
                _ => throw new InvalidOperationException(Local("请选择导出格式。", "Select an export format.")),
            };
            bool burn = preset != ExportPreset.Wave && captions.IsChecked == true;
            VideoQuality? quality = null;
            try
            {
                if (preset == ExportPreset.H264)
                {
                    int index = mode.SelectedIndex;
                    if (index < 0 || index >= QualityModes.Length)
                        throw new InvalidOperationException(Local("请选择质量模式。", "Select a quality mode."));
                    string text = value.Text?.Trim() ?? "";
                    if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double amount) &&
                        !double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out amount))
                        throw new ArgumentException(Local("请输入有效的质量数值。", "Enter a valid quality value."));
                    var requested = new VideoQuality(QualityModes[index], amount);
                    VideoQuality.Resolve(preset, requested, document.Length(sequence));
                    quality = requested;
                }
            }
            catch (Exception ex)
            {
                error.Text = ex.Message;
                return;
            }
            dialog.Close();
            _ = StartSequenceExport(sequence, preset, burn, quality);
        };
        dialog.Opened += (_, _) => value.Focus();
        _ = dialog.ShowDialog(this);
    }

    private async Task StartSequenceExport(ulong sequence, ExportPreset preset, bool burnCaptions, VideoQuality? quality)
    {
        if (picking) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            Operation operation = preset switch
            {
                ExportPreset.H264 => burnCaptions ? Operation.Video : Operation.CleanVideo,
                ExportPreset.ProRes => Operation.ProRes,
                ExportPreset.Wave => Operation.Wave,
                _ => throw new ArgumentOutOfRangeException(nameof(preset)),
            };
            string? path = await chooseFile(operation);
            if (path == null) return;
            while (document.PreviewPending) await Task.Delay(40);
            _ = Export(sequence, path, preset, burnCaptions, quality);
        }
        catch (Exception error)
        {
            status.Text = error.Message;
        }
        finally
        {
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    private void TimelineExportDialog()
    {
        if (document == null) return;
        EnsureApplied();
        sequenceViewer.EndOverlay();
        transport.Stop();
        var format = new ComboBox
        {
            ItemsSource = new[] { "OTIO", "FCPXML" },
            SelectedIndex = 0,
            Width = 180,
            HorizontalAlignment = HorizontalAlignment.Left,
            Tag = "timeline-format",
            Name = "timeline-format",
        };
        AutomationProperties.SetName(format, Local("时间线格式", "Timeline format"));
        var apply = new Button { Content = Labels.Apply, IsDefault = true, Tag = "timeline-confirm" };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true, Tag = "timeline-cancel" };
        var dialog = new Window
        {
            Title = Local("导出时间线", "Export timeline"),
            Width = 440,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = new StackPanel
            {
                Margin = new Thickness(16),
                Spacing = 10,
                Children =
                {
                    Field(Local("时间线格式", "Timeline format"), format),
                    new TextBlock { Text = Labels.ExchangeNotice, TextWrapping = TextWrapping.Wrap },
                    Row(apply, cancel),
                },
            },
        };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            if (format.SelectedIndex < 0)
            {
                format.SelectedIndex = 0;
                return;
            }
            Operation operation = format.SelectedIndex == 1 ? Operation.Fcpxml : Operation.Otio;
            dialog.Close();
            Pick(operation);
        };
        dialog.Opened += (_, _) => format.Focus();
        _ = dialog.ShowDialog(this);
    }
}
