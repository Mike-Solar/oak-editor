using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private void EditProjectSettings()
    {
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var current = document.Settings;
        var settings = new StackPanel { Margin = new Thickness(14), Spacing = 8 };
        void Add(string label, Control control) => settings.Children.Add(Field(label, control));
        ComboBox Choice(string label, string[] values, string value)
        {
            var box = new ComboBox { ItemsSource = values, SelectedIndex = Array.IndexOf(values, value),
                HorizontalAlignment = HorizontalAlignment.Stretch };
            Add(label, box);
            return box;
        }
        var working = Choice(Local("工作色彩空间", "Working space"), ["acescg", "srgb_legacy"], current.Working);
        var gamut = Choice(Local("输出色域", "Output gamut"), ["srgb", "displayp3", "bt2020"], current.Gamut);
        var transfer = Choice(Local("输出传递函数", "Output transfer"), ["srgb", "gamma22", "pq", "hlg"], current.Transfer);
        var config = new TextBox { Text = current.Config, PlaceholderText = Local("留空使用内置配置", "Empty for bundled config") };
        Add(Local("OCIO 配置文件", "OCIO configuration file"), config);
        string[] modes = [Local("默认", "Default"), Local("保存的副本旁", "Beside saved copy"), Local("自定义目录", "Custom directory")];
        var cache = Choice(Local("缓存位置", "Cache location"), modes, modes[Math.Clamp(current.CacheMode, 0, 2)]);
        var path = new TextBox { Text = current.CachePath, IsEnabled = cache.SelectedIndex == 2 };
        Add(Local("缓存目录", "Cache directory"), path);
        cache.SelectionChanged += (_, _) => path.IsEnabled = cache.SelectedIndex == 2;
        settings.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Local(
            "仅应用可信路径。重新打开工程后，外部 OCIO 文件和缓存路径需再次确认。未另存副本时，随工程缓存使用默认目录。",
            "Apply only trusted paths. Confirm external OCIO and cache paths again after reopening. Project-relative caches use the default until a copy is saved.") });
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var submit = new Button { Content = Labels.Apply, IsDefault = true };
        var cancel = new Button { Content = Labels.Discard, IsCancel = true };
        settings.Children.Add(error);
        settings.Children.Add(Row(submit, cancel));
        var dialog = new Window { Title = Local("项目属性", "Project properties"), Width = 480, Height = 620,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new ScrollViewer { Content = settings } };
        cancel.Click += (_, _) => dialog.Close();
        submit.Click += (_, _) =>
        {
            try
            {
                static string Selected(ComboBox box) => box.SelectedItem as string ?? throw new InvalidOperationException(Labels.Select);
                var next = new ProjectSettings(Selected(working), Selected(gamut), Selected(transfer),
                    config.Text?.Trim() ?? "", cache.SelectedIndex, cache.SelectedIndex == 2 ? path.Text?.Trim() ?? "" : "");
                Change(() =>
                {
                    document.ApplySettings(next);
                    timeline.Thumbnails.ClearImages();
                });
                if (sourceViewer.Id != null) sourceViewer.Seek(sourceViewer.Position);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(this);
    }
}
