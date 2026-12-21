using Avalonia.Controls.Primitives;
using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record ChannelPresetChoice(string Name, Func<AudioRouting>? Routing)
    {
        public override string ToString() => Name;
    }

    private void EditChannels(Footage item)
    {
        EnsureApplied();
        var dialog = ChannelDialog(item, document.AudioRouting(item.Id), routing =>
            Change(() => document.SetAudioRouting(item.Id, routing)));
        _ = dialog.ShowDialog(this);
    }

    private static Window ChannelDialog(Footage item, AudioRouting current, Action<AudioRouting> commit)
    {
        ChannelPresets.Validate(current);
        var culture = CultureInfo.CurrentCulture;
        string inputName = Local("输入", "Input");
        string outputName = Local("输出", "Output");
        var window = new Window
        {
            Title = $"{Local("音频声道", "Channel routing")} · {System.IO.Path.GetFileName(item.Path)}",
            Width = 720, Height = 650, MinWidth = 300, MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Background = Panels.Surface
        };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var inputCount = new TextBox { Text = current.Inputs.ToString(culture), Width = 72 };
        var outputCount = new TextBox { Text = current.Outputs.ToString(culture), Width = 72 };
        var automatic = new CheckBox { Content = Local("自动路由", "Automatic routing") };
        var matrix = new Grid { ColumnSpacing = 4, RowSpacing = 4 };
        var gainCells = new TextBox[0, 0];
        var gains = current.Gains.ToArray();
        int inputs = current.Inputs, outputs = current.Outputs;
        bool updating = false;

        TextBlock Text(string value, bool muted = false) => new()
        {
            Text = value, Foreground = muted ? Panels.Muted : Panels.Text,
            TextWrapping = TextWrapping.Wrap
        };

        var presetChoices = new List<ChannelPresetChoice>
        {
            new(Local("自定义", "Custom"), null),
            new(Local("混合为单声道", "Mix to mono"), () => new AudioRouting(inputs, 1, Enumerable.Repeat(1d / inputs, inputs).ToArray(), false)),
            new(Local("立体声", "Stereo"), () => inputs == 1 ? ChannelPresets.Create(ChannelPreset.MonoDuplicate) : ChannelPresets.Identity(inputs, 2)),
            new(Local("四声道", "Quad"), () => ChannelPresets.Create(ChannelPreset.Quad)),
            new("5.1", () => ChannelPresets.Create(ChannelPreset.Surround51)),
            new("7.1", () => ChannelPresets.Create(ChannelPreset.Surround71)),
            new(Local("单位映射", "Identity"), () => ChannelPresets.Identity(inputs, outputs)),
            new(Local("全部静音", "Mute all"), () => ChannelPresets.Mute(inputs, outputs))
        };
        if (inputs > 1)
        {
            presetChoices.Add(new(Local("仅左声道", "Left only"), () => ChannelPresets.Create(ChannelPreset.LeftSoloDuplicate)));
            presetChoices.Add(new(Local("仅右声道", "Right only"), () => ChannelPresets.Create(ChannelPreset.RightSoloDuplicate)));
            presetChoices.Add(new(Local("交换左右声道", "Swap stereo"), () => ChannelPresets.Create(ChannelPreset.StereoSwap)));
        }
        else presetChoices.Add(new(Local("单声道复制到左右声道", "Duplicate mono to stereo"), () => ChannelPresets.Create(ChannelPreset.MonoDuplicate)));
        var presets = new ComboBox { ItemsSource = presetChoices, SelectedIndex = 0, MinWidth = 190 };
        AutomationProperties.SetName(presets, Local("预设", "Preset"));
        AutomationProperties.SetName(inputCount, Local("输入声道数", "Input channels"));
        AutomationProperties.SetName(outputCount, Local("输出声道数", "Output channels"));

        void SetCustomEnabled()
        {
            bool enabled = automatic.IsChecked != true;
            inputCount.IsReadOnly = true;
            outputCount.IsEnabled = matrix.IsEnabled = enabled;
        }

        void MarkCustom()
        {
            if (!updating) presets.SelectedIndex = 0;
        }

        void Rebuild()
        {
            matrix.Children.Clear();
            matrix.ColumnDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", inputs + 1)));
            matrix.RowDefinitions = new(string.Join(",", Enumerable.Repeat("Auto", outputs + 1)));
            var corner = Text(Local("输出 ↓ / 输入 →", "Output ↓ / Input →"), muted: true);
            corner.VerticalAlignment = VerticalAlignment.Center;
            matrix.Children.Add(corner);
            for (int input = 0; input < inputs; input++)
            {
                var label = Text($"{inputName} {input + 1}", muted: true);
                label.HorizontalAlignment = HorizontalAlignment.Center;
                label.VerticalAlignment = VerticalAlignment.Center;
                Grid.SetColumn(label, input + 1);
                matrix.Children.Add(label);
            }
            gainCells = new TextBox[outputs, inputs];
            var labels = ChannelPresets.OutputLabels(outputs);
            for (int output = 0; output < outputs; output++)
            {
                var label = Text($"{outputName} {output + 1} · {labels[output]}", muted: true);
                label.VerticalAlignment = VerticalAlignment.Center;
                label.Margin = new Thickness(0, 0, 5, 0);
                Grid.SetRow(label, output + 1);
                matrix.Children.Add(label);
                for (int input = 0; input < inputs; input++)
                {
                    int row = output, column = input;
                    var cell = new TextBox
                    {
                        Text = gains[output * inputs + input].ToString("G", culture),
                        Width = 64, MinWidth = 52, HorizontalContentAlignment = HorizontalAlignment.Center
                    };
                    AutomationProperties.SetName(cell, $"{outputName} {output + 1} / {inputName} {input + 1}");
                    cell.TextChanged += (_, _) =>
                    {
                        if (updating || row >= outputs || !ReferenceEquals(cell, gainCells[row, column])) return;
                        if (TryGain(cell.Text, out double gain))
                        {
                            if (gain == gains[row * inputs + column]) return;
                            gains[row * inputs + column] = gain;
                        }
                        MarkCustom();
                    };
                    Grid.SetRow(cell, output + 1);
                    Grid.SetColumn(cell, input + 1);
                    matrix.Children.Add(cell);
                    gainCells[output, input] = cell;
                }
            }
        }

        bool TryReadCounts(out int nextInputs, out int nextOutputs)
        {
            nextInputs = current.Inputs;
            return int.TryParse(outputCount.Text, NumberStyles.Integer, culture, out nextOutputs) &&
                nextOutputs is >= 1 and <= 8;
        }

        void ResizeFromFields()
        {
            if (updating || !TryReadCounts(out int nextInputs, out int nextOutputs) ||
                nextInputs == inputs && nextOutputs == outputs) return;
            var next = ChannelPresets.Resize(new(inputs, outputs, gains.ToArray(), false), nextInputs, nextOutputs);
            outputs = nextOutputs;
            gains = next.Gains;
            updating = true;
            try { Rebuild(); }
            finally { updating = false; }
            MarkCustom();
        }

        void Load(AudioRouting routing)
        {
            updating = true;
            try
            {
                outputs = routing.Outputs;
                gains = routing.Gains.ToArray();
                inputCount.Text = inputs.ToString(culture);
                outputCount.Text = outputs.ToString(culture);
                automatic.IsChecked = routing.Automatic;
                Rebuild();
            }
            finally { updating = false; }
            SetCustomEnabled();
        }

        inputCount.TextChanged += (_, _) => ResizeFromFields();
        outputCount.TextChanged += (_, _) => ResizeFromFields();
        automatic.IsCheckedChanged += (_, _) => SetCustomEnabled();
        presets.SelectionChanged += (_, _) =>
        {
            if (updating || presets.SelectedItem is not ChannelPresetChoice { Routing: not null } choice)
                return;
            error.Text = null;
            var chosen = choice.Routing();
            if (chosen.Inputs != inputs)
                chosen = ChannelPresets.Resize(chosen, inputs, chosen.Outputs);
            Load(chosen);
        };

        AudioRouting ReadRouting()
        {
            if (automatic.IsChecked == true) return current with { Automatic = true };
            if (!TryReadCounts(out int nextInputs, out int nextOutputs))
            {
                outputCount.Focus();
                throw new ArgumentException(Local("输出声道数须为 1 到 8 的整数。",
                    "Output channel counts must be integers from 1 through 8."));
            }
            if (nextInputs != inputs || nextOutputs != outputs) ResizeFromFields();
            var result = new double[checked(inputs * outputs)];
            for (int output = 0; output < outputs; output++)
                for (int input = 0; input < inputs; input++)
                {
                    var cell = gainCells[output, input];
                    if (!TryGain(cell.Text, out double gain))
                    {
                        cell.Focus();
                        throw new ArgumentException(Local("每个增益须为 -4 到 4 之间的有限数值。",
                            "Every gain must be a finite number from -4 through 4."));
                    }
                    result[output * inputs + input] = gain;
                }
            return new(inputs, outputs, result, automatic.IsChecked == true);
        }

        bool TryGain(string? text, out double gain) =>
            double.TryParse(text, NumberStyles.Float, culture, out gain) &&
            double.IsFinite(gain) && gain is >= ChannelPresets.MinimumGain and <= ChannelPresets.MaximumGain;

        var reset = new Button { Content = Local("重置为自动", "Reset to automatic") };
        reset.Click += (_, _) =>
        {
            MarkCustom();
            Load(ChannelPresets.Identity(inputs, Math.Min(inputs, 8)) with { Automatic = true });
            error.Text = null;
        };
        var cancel = new Button { Content = Local("取消", "Cancel") };
        cancel.Click += (_, _) => window.Close();
        var ok = new Button { Content = Local("确定", "OK"), IsDefault = true };
        ok.Click += (_, _) =>
        {
            try { commit(ReadRouting()); window.Close(); }
            catch (Exception exception) { error.Text = exception.Message; }
        };

        var counts = new WrapPanel
        {
            Children =
            {
                Field(Local("输入声道数", "Input channels"), inputCount),
                Field(Local("输出声道数", "Output channels"), outputCount)
            }
        };
        var matrixBorder = new Border
        {
            BorderBrush = Panels.NodeBorder, BorderThickness = new Thickness(1),
            Background = Panels.NodeCard, Padding = new Thickness(8), Child = matrix
        };
        window.Content = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new StackPanel
            {
                Spacing = 12, Margin = new Thickness(16),
                Children =
                {
                    Text(Local("每行对应一个输出声道，每列对应一个输入声道。0 为静音，1 为原音量，负值反相。",
                        "Gains are arranged by output row and input column. Signed gains support mute, reordering, and weighted mixes."), muted: true),
                    Field(Local("预设", "Preset"), presets), counts,
                    new WrapPanel { Children = { automatic, reset } },
                    Text(Local("声道映射应用于整份素材。立体声预览和导出会将多声道混合为左右声道。",
                        "Routing applies to the entire source. Stereo preview and export mix multichannel audio down to left and right."), muted: true),
                    new ScrollViewer { HorizontalScrollBarVisibility = ScrollBarVisibility.Auto,
                        VerticalScrollBarVisibility = ScrollBarVisibility.Disabled, Content = matrixBorder }, error,
                    Row(ok, cancel)
                }
            }
        };
        Load(current);
        return window;
    }
}
