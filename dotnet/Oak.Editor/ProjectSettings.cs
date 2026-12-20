using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private void EditProjectSettings()
    {
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var dialog = new Window { Title = Local("项目属性", "Project properties"), Width = 740, Height = 760,
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var current = document.Settings;
        var sources = document.Sources;
        var sequences = document.Sequences;
        var settings = new PropertyDetails { Margin = new Thickness(14) };
        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        void Add(string label, Control control) => settings.Children.Add(Field(label, control));
        ComboBox Choice(string name, string label, string[] values, string value)
        {
            var box = new ComboBox { Name = name, ItemsSource = values, SelectedIndex = Array.IndexOf(values, value),
                HorizontalAlignment = HorizontalAlignment.Stretch };
            Add(label, box);
            return box;
        }
        string SourceLabel(Footage source)
        {
            string name = Path.GetFileName(source.Path);
            return name.Length == 0
                ? FormattableString.Invariant($"{PropertyDetails.Text("素材", "Source")} {source.Id}")
                : name;
        }

        settings.Section(Labels.Project);
        settings.Detail(Labels.Name, document.ProjectName);
        settings.Detail(PropertyDetails.Text("素材数量", "Sources"), sources.Count.ToString());
        settings.Detail(PropertyDetails.Text("序列数量", "Sequences"), sequences.Count.ToString());

        settings.Section(PropertyDetails.Text("存储", "Storage"));
        if (HasWriterLease && targetLibrary is { } target)
        {
            settings.Detail(PropertyDetails.Text("类型", "Type"), target.Remote
                ? PropertyDetails.Text("PostgreSQL 项目库", "PostgreSQL library")
                : PropertyDetails.Text("SQLite 项目库", "SQLite library"));
            if (!target.Remote) settings.Detail(PropertyDetails.Text("项目库", "Library"), target.Path);
            settings.Detail(PropertyDetails.Text("修订", "Revision"), liveRevision.Sequence.ToString());
        }
        else if (document.SavedPath is { } saved)
        {
            settings.Detail(PropertyDetails.Text("类型", "Type"), PropertyDetails.Text("独立副本", "Saved copy"));
            settings.Detail(PropertyDetails.Text("路径", "Path"), saved);
        }
        else settings.Detail(PropertyDetails.Text("类型", "Type"), Labels.WorkingCopy);

        settings.Section(PropertyDetails.Text("素材", "Sources"));
        settings.Detail(PropertyDetails.Text("视频素材", "Video sources"),
            sources.Count(source => source.Width > 0 && source.Height > 0).ToString());
        settings.Detail(PropertyDetails.Text("纯音频素材", "Audio-only sources"),
            sources.Count(source => source.HasAudio && (source.Width <= 0 || source.Height <= 0)).ToString());
        settings.Detail(PropertyDetails.Text("含音频素材", "Sources with audio"), sources.Count(source => source.HasAudio).ToString());
        var sourceList = sources.ToList();
        var sourceItems = new List<string> { PropertyDetails.Text("选择素材…", "Select a source…") };
        sourceItems.AddRange(sourceList.Select(SourceLabel));
        var sourcePicker = new ComboBox
        {
            ItemsSource = sourceItems,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var sourceDetails = new PropertyDetails();
        sourcePicker.SelectionChanged += (_, _) =>
        {
            sourceDetails.Children.Clear();
            int index = sourcePicker.SelectedIndex - 1;
            if (index >= 0 && index < sourceList.Count) sourceDetails.AddSource(sourceList[index]);
        };
        settings.Children.Add(sourcePicker);
        settings.Children.Add(sourceDetails);

        settings.Section(Labels.SequenceMenu);
        var sequenceList = sequences.ToList();
        var sequenceItems = new List<string> { PropertyDetails.Text("选择序列…", "Select a sequence…") };
        sequenceItems.AddRange(sequenceList.Select(sequence => sequence.Name));
        var sequencePicker = new ComboBox
        {
            ItemsSource = sequenceItems,
            SelectedIndex = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var sequenceDetails = new PropertyDetails();
        sequencePicker.Tag = "project-sequence";
        // The native document belongs to the editor thread. Fetch only the
        // selected sequence, never enumerate project content on a pool thread.
        sequencePicker.SelectionChanged += (_, _) =>
        {
            sequenceDetails.Children.Clear();
            int index = sequencePicker.SelectedIndex - 1;
            if ((uint)index >= sequenceList.Count) return;
            var sequence = sequenceList[index];
            try
            {
                sequenceDetails.AddSequence(sequence, FrameTime.Count(document.Length(sequence.Id), sequence.FrameRate),
                    document.Tracks(sequence.Id), document.ReadCaptions(sequence.Id));
                error.Text = "";
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        var editSequence = new Button { Content = Local("序列属性…", "Sequence properties…"), IsEnabled = false };
        editSequence.Click += (_, _) =>
        {
            int index = sequencePicker.SelectedIndex - 1;
            if ((uint)index >= sequenceList.Count) return;
            EditSequenceProperties(sequenceList[index], dialog, updated =>
            {
                sequenceList[index] = updated;
                sequenceItems[index + 1] = updated.Name;
                sequencePicker.ItemsSource = sequenceItems.ToArray();
                sequencePicker.SelectedIndex = index + 1;
            });
        };
        sequencePicker.SelectionChanged += (_, _) => editSequence.IsEnabled = sequencePicker.SelectedIndex > 0;
        var pickerRow = new Grid { ColumnDefinitions = new ColumnDefinitions("*,Auto"), ColumnSpacing = 8 };
        Grid.SetColumn(editSequence, 1);
        pickerRow.Children.Add(sequencePicker);
        pickerRow.Children.Add(editSequence);
        settings.Children.Add(pickerRow);
        if (sequenceList.Count > 0)
            sequencePicker.SelectedIndex = 1 + Math.Max(0, sequenceList.FindIndex(s => s.Id == selection));
        settings.Children.Add(sequenceDetails);

        settings.Section(PropertyDetails.Text("色彩与输出", "Colour and output"));
        Add(Local("工作色彩空间", "Working space"), new TextBlock { Text = "ACEScg" });
        var gamut = Choice("gamut", Local("输出色域", "Output gamut"), ["srgb", "displayp3", "bt2020"], current.Gamut);
        var transfer = Choice("transfer", Local("输出传递函数", "Output transfer"), ["srgb", "gamma22", "pq", "hlg"], current.Transfer);
        var config = new TextBox { Text = current.Config, PlaceholderText = Local("留空使用内置配置", "Empty for bundled config") };
        Add(Local("OCIO 配置文件", "OCIO configuration file"), config);

        settings.Section(PropertyDetails.Text("缓存", "Cache"));
        string[] modes = [Local("默认", "Default"), Local("保存的副本旁", "Beside saved copy"), Local("自定义目录", "Custom directory")];
        var cache = Choice("cache", Local("缓存位置", "Cache location"), modes, modes[Math.Clamp(current.CacheMode, 0, 2)]);
        var path = new TextBox { Text = current.CachePath, IsEnabled = cache.SelectedIndex == 2 };
        Add(Local("缓存目录", "Cache directory"), path);
        cache.SelectionChanged += (_, _) => path.IsEnabled = cache.SelectedIndex == 2;
        settings.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Local(
            "仅应用可信路径。重新打开工程后，外部 OCIO 文件和缓存路径需再次确认。未另存副本时，随工程缓存使用默认目录。",
            "Apply only trusted paths. Confirm external OCIO and cache paths again after reopening. Project-relative caches use the default until a copy is saved.") });

        var submit = new Button { Content = PropertyDetails.Text("确定", "OK"), IsDefault = true };
        var cancel = new Button { Content = PropertyDetails.Text("取消", "Cancel"), IsCancel = true };
        var footer = new StackPanel
        {
            Margin = new Thickness(14, 0, 14, 14),
            Spacing = 8,
            Children = { error, Row(submit, cancel) }
        };
        var content = new Grid { RowDefinitions = new RowDefinitions("*,Auto") };
        var scroll = new ScrollViewer { Content = settings };
        Grid.SetRow(footer, 1);
        content.Children.Add(scroll);
        content.Children.Add(footer);
        dialog.Content = content;
        cancel.Click += (_, _) => dialog.Close();
        submit.Click += (_, _) =>
        {
            try
            {
                static string Selected(ComboBox box) => box.SelectedItem as string ?? throw new InvalidOperationException(Labels.Select);
                var next = new ProjectSettings("acescg", Selected(gamut), Selected(transfer),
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
