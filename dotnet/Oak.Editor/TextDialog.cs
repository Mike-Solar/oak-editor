using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Button addTitle = null!;

    private bool OpenTitle(ulong clip)
    {
        if (selected is not { } seq || !document.Tracks(seq.Id).Any(t =>
            t.Media == TrackMedia.Video && t.Blocks.Any(b => b.Id == clip))) return false;
        bool opened = false;
        Try(() =>
        {
            var view = document.Graph(seq.Id, clip);
            if (!view.Locked && document.Title(view) is { } title)
            {
                TextDialog(view, title.Text);
                opened = true;
            }
        });
        return opened;
    }

    private void TextDialog(EffectGraph? view, string original)
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        var caption = view == null ? Labels.AddTextClip : Labels.EditTextClip;
        var dialog = new Window
        {
            Title = caption, Width = 470, Height = view == null ? 405 : 320,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var body = new TextBox { Tag = "title", Text = original, AcceptsReturn = true, MinHeight = 140,
            TextWrapping = TextWrapping.Wrap };
        var first = new TextBox { Width = 120, Text = sequenceViewer.Position.ToString() };
        var duration = new TextBox { Width = 120, Text = "90" };
        var lanes = document.Tracks(seq.Id).Where(t => t.Media == TrackMedia.Video && !t.Locked).ToArray();
        var lane = new ComboBox { ItemsSource = lanes.Select(t => $"V{t.Index + 1}").Prepend(Labels.NewVideo).ToArray(),
            SelectedIndex = 0 };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = Labels.Apply };
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            try
            {
                if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
                var text = body.Text ?? "";
                if (string.IsNullOrWhiteSpace(text) || text.Contains('\0')) throw new ArgumentException(Labels.InvalidTitle);
                if (view != null)
                {
                    if (text != original) Change(() => document.ReviseTitle(view, original, text));
                }
                else
                {
                    if (!long.TryParse(first.Text, out long start) || !long.TryParse(duration.Text, out long count) ||
                        start < 0 || count < 1 || start > int.MaxValue - count || lane.SelectedIndex < 0)
                        throw new ArgumentException(Labels.InvalidTitle);
                    ulong? track = lane.SelectedIndex == 0 ? null : lanes[lane.SelectedIndex - 1].Id;
                    Change(() => document.PlaceTitle(seq.Id, track, start, start + count, text));
                    sequenceViewer.Seek(start);
                }
                dialog.Close();
            }
            catch (Exception e) { error.Text = e.Message; }
        };
        var content = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        if (view == null) content.Children.Add(Row(Field(Labels.StartFrame, first),
            Field(Labels.FrameCount, duration), Field(Labels.Tracks, lane)));
        content.Children.Add(body);
        content.Children.Add(error);
        content.Children.Add(Row(apply, cancel));
        dialog.Content = new ScrollViewer { Content = content };
        dialog.Opened += (_, _) => body.Focus();
        _ = dialog.ShowDialog(this);
    }

    private void ConvertTitleDialog()
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        var ids = timeline.Selection();
        if (ids.Length == 0) { status.Text = Labels.Select; return; }
        var revision = document.Revision;
        var tracks = document.ReadCaptions(seq.Id).Tracks.Where(t => !t.Locked).ToArray();
        var target = new ComboBox { ItemsSource = tracks.Select(t => $"{t.Name} ({t.Language})")
            .Prepend(Labels.AddCaptionTrack).ToArray(), SelectedIndex = 0 };
        var language = new TextBox { Text = "und", Width = 100 };
        target.SelectionChanged += (_, _) => language.IsEnabled = target.SelectedIndex == 0;
        var dialog = new Window { Title = Local("文字转字幕", "Convert text to captions"),
            Width = 480, Height = 325, WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        var apply = new Button { Content = Labels.Apply };
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => dialog.Close();
        apply.Click += (_, _) =>
        {
            try
            {
                if (selected?.Id != seq.Id || revision != document.Revision || target.SelectedIndex < 0)
                    throw new InvalidOperationException(Labels.Select);
                Guid? track = target.SelectedIndex == 0 ? null : tracks[target.SelectedIndex - 1].Id;
                Change(() => document.ConvertTitles(seq.Id, ids, track, language.Text?.Trim() ?? ""));
                right.Select(2);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        dialog.Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(16), Spacing = 10,
            Children = {
                new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Local(
                    $"已选 {ids.Length} 个片段。仅支持可见且未锁定轨道上的无特效静态文字。原片段会停用，字幕保留文字和时间，不保留原样式。",
                    $"{ids.Length} selected. Use static text without effects on visible unlocked tracks. Originals will be disabled. Captions keep text and timing but lose styling.") },
                target, Field(Local("语言", "Language"), language), error, Row(apply, cancel)
            } } };
        _ = dialog.ShowDialog(this);
    }
}
