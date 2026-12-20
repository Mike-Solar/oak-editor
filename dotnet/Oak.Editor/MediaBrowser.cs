using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Quercus;

internal sealed partial class Workspace
{
    private readonly TextBox mediaSearch = new() { PlaceholderText = Labels.SearchMedia };
    private readonly ComboBox bins = new() { HorizontalAlignment = HorizontalAlignment.Stretch };
    private readonly ScrollViewer mediaScroll = new() { HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
    private readonly WrapPanel mediaActions = new();
    private readonly TextBlock mediaCount = new() { Foreground = Brushes.Silver, VerticalAlignment = VerticalAlignment.Center };
    private Panel rows = new StackPanel();
    private Button listMode = null!, gridMode = null!;
    private bool gridMedia, loadingBins;
    private ulong? chosenMedia;
    private IReadOnlyList<Sequence> binSequences = [];
    private IReadOnlyList<Footage> binSources = [];
    private sealed record Folder(ulong? Id, string Name)
    {
        public override string ToString() => Name;
    }
    private IReadOnlyList<EditorSession.BinEntry> entries = [];
    private readonly Dictionary<ulong, Button> mediaButtons = [];
    private readonly List<(Footage Source, Image Image)> posters = [];
    private CancellationTokenSource? posterRequest;

    private Control BuildBrowser()
    {
        listMode = ActionButton(Labels.ListView, () => SetBrowser(false));
        gridMode = ActionButton(Labels.GridView, () => SetBrowser(true));
        var tools = new WrapPanel { Children = {
            ActionButton(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"),
            ActionButton(Labels.SaveCopy, () => Pick(Operation.Save), "Ctrl+Shift+S"), listMode, gridMode, mediaCount } };
        AutomationProperties.SetName(mediaSearch, Labels.SearchMedia);
        AutomationProperties.SetName(bins, Labels.MediaBins);
        mediaSearch.TextChanged += (_, _) => Try(DrawBrowser);
        bins.SelectionChanged += (_, _) => { if (!loadingBins) Try(DrawBrowser); };
        mediaScroll.ScrollChanged += (_, _) => RefreshPosters();
        var top = new StackPanel { Spacing = 4, Children = { tools, bins, mediaSearch } };
        var bottom = new StackPanel { Spacing = 3, Children = { mediaActions, createCameras } };
        DockPanel.SetDock(top, Dock.Top);
        DockPanel.SetDock(bottom, Dock.Bottom);
        return new DockPanel { Margin = new Thickness(6), Children = { top, bottom, mediaScroll } };
    }

    private void ReloadBrowser(IReadOnlyList<Sequence> sequences, IReadOnlyList<Footage> sources)
    {
        binSequences = sequences;
        binSources = sources;
        entries = document.BinEntries;
        var previous = (bins.SelectedItem as Folder)?.Id;
        var folders = new List<Folder> { new(null, Labels.AllMedia) };
        var paths = new Dictionary<ulong, string>();
        foreach (var entry in entries)
        {
            if (entry.Folder == null) continue;
            string prefix = entry.Parent is ulong parent ? paths.GetValueOrDefault(parent, "") + " / " : "";
            paths[entry.Id] = prefix + (entry.Folder.Length == 0 ? $"#{entry.Id}" : entry.Folder);
            folders.Add(new(entry.Id, "▸ " + paths[entry.Id]));
        }
        loadingBins = true;
        bins.IsVisible = folders.Count > 1;
        bins.ItemsSource = folders;
        bins.SelectedIndex = Math.Max(0, folders.FindIndex(f => f.Id == previous));
        loadingBins = false;
        DrawBrowser();
    }

    private void SetBrowser(bool grid)
    {
        gridMedia = grid;
        DrawBrowser();
    }

    private void DrawBrowser()
    {
        StopBrowser();
        mediaButtons.Clear();
        proxyButtons.Clear();
        mediaActions.Children.Clear();
        rows = gridMedia ? new WrapPanel() : new StackPanel { Spacing = 1 };
        mediaScroll.Content = rows;
        listMode.Background = gridMedia ? Panels.Surface : Panels.Accent;
        gridMode.Background = gridMedia ? Panels.Accent : Panels.Surface;
        string query = mediaSearch.Text?.Trim() ?? "";
        var folder = (bins.SelectedItem as Folder)?.Id;
        var visible = new HashSet<ulong>();
        if (folder is ulong root)
        {
            visible.Add(root);
            foreach (var entry in entries)
                if (entry.Parent is ulong parent && visible.Contains(parent)) visible.Add(entry.Id);
        }
        bool Match(ulong id, string name) => (folder == null || visible.Contains(id)) &&
            name.Contains(query, StringComparison.OrdinalIgnoreCase);
        foreach (var seq in binSequences.Where(s => Match(s.Id, s.Name)))
        {
            var entry = MediaEntry(seq.Name, "▤", $"{seq.Width} × {seq.Height}", () =>
            {
                EnsureApplied();
                Fill(seq);
                DrawBrowser();
                status.Text = $"{Labels.Editing}   {seq.Name}";
            });
            entry.Background = selection == seq.Id ? Brush.Parse("#304458") : Panels.Surface;
            ToolTip.SetTip(entry, $"{seq.Name} · {seq.FrameRate.Numerator}/{seq.FrameRate.Denominator} fps");
            rows.Children.Add(entry);
        }
        foreach (var item in binSources)
        {
            string name = Path.GetFileName(item.Path);
            if (!Match(item.Id, name)) continue;
            var entry = MediaEntry(name, item.Width > 0 ? "▶" : "♫", item.Width > 0 ?
                $"{item.Width} × {item.Height}" : Path.GetExtension(name), () => ChooseMedia(item), item);
            entry.IsEnabled = item.Width > 0 || item.HasAudio;
            entry.DoubleTapped += (_, _) => Try(() => ShowSource(item));
            entry.KeyDown += (_, e) =>
            {
                if (e.Key == Key.Enter) { Try(() => ShowSource(item)); e.Handled = true; }
            };
            ToolTip.SetTip(entry, item.Path);
            mediaButtons.Add(item.Id, entry);
            var row = new DockPanel { LastChildFill = true };
            if (item.Width > 0)
            {
                var angle = AngleSelector(item);
                DockPanel.SetDock(angle, Dock.Left);
                row.Children.Add(angle);
            }
            row.Children.Add(entry);
            if (gridMedia) row.Width = 148;
            rows.Children.Add(row);
        }
        mediaCount.Text = $"  {rows.Children.Count}";
        if (chosenMedia is ulong id && mediaButtons.ContainsKey(id))
            ChooseMedia(binSources.First(f => f.Id == id));
        RefreshPosters();
    }

    private Button MediaEntry(string name, string icon, string info, Action select, Footage? source = null)
    {
        var button = ActionButton(name, select);
        button.HorizontalAlignment = button.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        button.Padding = new Thickness(5, 3);
        button.Background = Panels.Surface;
        AutomationProperties.SetName(button, name);
        var label = new TextBlock { Text = name, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center };
        var symbol = new TextBlock { Text = icon, Foreground = Brushes.LightSkyBlue, VerticalAlignment = VerticalAlignment.Center };
        if (gridMedia)
        {
            var tile = new Grid { Height = 65, Background = Brush.Parse("#151617"), Children = { symbol } };
            symbol.HorizontalAlignment = HorizontalAlignment.Center;
            if (source is { Width: > 0, Height: > 0 } video)
            {
                var image = new Image { Stretch = Stretch.Uniform };
                tile.Children.Add(image);
                posters.Add((video, image));
            }
            button.Width = source is { Width: > 0 } ? 122 : 146;
            button.Content = new StackPanel { Spacing = 4, Children = { tile, label } };
        }
        else
        {
            var detail = new TextBlock { Text = info, FontSize = 10, Foreground = Brushes.Silver, VerticalAlignment = VerticalAlignment.Center };
            var line = new Grid { ColumnDefinitions = new("18,*,Auto"), ColumnSpacing = 4, Children = { symbol, label, detail } };
            Grid.SetColumn(label, 1);
            Grid.SetColumn(detail, 2);
            line.SizeChanged += (_, _) => detail.IsVisible = line.Bounds.Width > 192;
            button.Content = line;
        }
        return button;
    }

    private void ChooseMedia(Footage item)
    {
        if (chosenMedia is ulong old && mediaButtons.TryGetValue(old, out var before)) before.Background = Panels.Surface;
        chosenMedia = item.Id;
        mediaActions.Children.Clear();
        proxyButtons.Clear();
        if (!mediaButtons.TryGetValue(item.Id, out var current) || !current.IsEnabled) return;
        current.Background = Panels.Accent;
        mediaActions.Children.Add(ActionButton(Labels.OpenMedia, () => ShowSource(item)));
        var append = ActionButton(item.HasAudio ? item.Width > 0 ? Labels.AppendLinked : Labels.AppendAudio : Labels.Append,
            () => AppendMedia(item));
        append.IsEnabled = selected != null;
        mediaActions.Children.Add(append);
        if (item.Width > 0) mediaActions.Children.Add(ProxyButton(item.Id));
    }

    private void StopBrowser()
    {
        posterRequest?.Cancel();
        foreach (var (_, image) in posters)
        {
            var old = image.Source as WriteableBitmap;
            image.Source = null;
            old?.Dispose();
        }
        posters.Clear();
    }

    private void RefreshPosters()
    {
        posterRequest?.Cancel();
        if (!mediaScroll.IsEffectivelyVisible || posters.Count == 0 || windowClosed) return;
        posterRequest = new();
        _ = LoadPosters(posterRequest);
    }

    private async Task LoadPosters(CancellationTokenSource owner)
    {
        var token = owner.Token;
        try
        {
            await Task.Delay(80, token);
            foreach (var (source, image) in posters.ToArray())
            {
                token.ThrowIfCancellationRequested();
                var point = image.TranslatePoint(default, mediaScroll);
                if (point == null || point.Value.Y < -80 || point.Value.Y > mediaScroll.Bounds.Height)
                {
                    var old = image.Source as WriteableBitmap;
                    image.Source = null;
                    old?.Dispose();
                    continue;
                }
                if (image.Source != null) continue;
                var video = new VideoSource(source.Id, source.Path, new(0, 1), source.Width, source.Height);
                double scale = Math.Min(220d / source.Width, 130d / source.Height);
                try
                {
                    var frame = await document.ThumbnailAsync(video, Math.Max(1, (int)(source.Width * scale)),
                        Math.Max(1, (int)(source.Height * scale)), token);
                    token.ThrowIfCancellationRequested();
                    image.Source = ThumbnailLayer.Create(frame);
                }
                catch (InvalidDataException) when (!token.IsCancellationRequested) { continue; }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        finally
        {
            if (posterRequest == owner) posterRequest = null;
            owner.Dispose();
        }
    }
}
