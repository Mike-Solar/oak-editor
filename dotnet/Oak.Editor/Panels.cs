using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed class Panels : DockPanel
{
    internal static readonly IBrush Surface = Brush.Parse("#242424");
    internal static readonly IBrush Accent = Brush.Parse("#4A90D9");
    private readonly StackPanel strip = new() { Orientation = Orientation.Horizontal, Spacing = 1 };
    private readonly Grid host = new();
    private readonly ScrollViewer scroll;
    private int index = -1;

    public Panels(params (string Title, Control Panel)[] tabs)
    {
        Background = Surface;
        ClipToBounds = true;
        scroll = new ScrollViewer
        {
            Content = strip, HorizontalScrollBarVisibility = ScrollBarVisibility.Hidden,
            VerticalScrollBarVisibility = ScrollBarVisibility.Disabled
        };
        scroll.AddHandler(PointerWheelChangedEvent, ScrollTabs, Avalonia.Interactivity.RoutingStrategies.Tunnel);
        SetDock(scroll, Dock.Top);
        Children.Add(scroll);
        Children.Add(host);
        foreach (var (title, panel) in tabs)
        {
            int i = host.Children.Count;
            var button = new Button
            {
                Content = title, Foreground = Brushes.White, CornerRadius = new(0),
                Padding = new Thickness(13, 4), FontSize = 13, BorderThickness = new(0)
            };
            AutomationProperties.SetName(button, title);
            ToolTip.SetTip(button, title);
            button.Click += (_, _) => Select(i);
            button.KeyDown += (_, e) =>
            {
                if (e.Key is not (Key.Right or Key.Left)) return;
                Select((i + (e.Key == Key.Right ? 1 : -1) + tabs.Length) % tabs.Length);
                strip.Children[index].Focus();
                e.Handled = true;
            };
            strip.Children.Add(button);
            host.Children.Add(panel);
        }
        Select(0);
    }

    internal event Action<int>? Changed;

    internal void Select(int i)
    {
        if (index == i) return;
        if (index >= 0 && host.Children[index] is Viewer viewer) viewer.Pause();
        index = i;
        for (int j = 0; j < host.Children.Count; j++)
        {
            host.Children[j].IsVisible = j == i;
            ((Button)strip.Children[j]).Background = j == i ? Accent : Surface;
        }
        strip.Children[i].BringIntoView();
        Changed?.Invoke(i);
    }

    private void ScrollTabs(object? sender, PointerWheelEventArgs e)
    {
        double limit = scroll.Extent.Width - scroll.Viewport.Width;
        if (limit <= 0) return;
        double delta = Math.Abs(e.Delta.X) > Math.Abs(e.Delta.Y) ? e.Delta.X : e.Delta.Y;
        scroll.Offset = new Vector(Math.Clamp(scroll.Offset.X - delta * 48, 0, limit), 0);
        e.Handled = true;
    }
}

internal sealed partial class Workspace
{
    private readonly StackPanel history = new() { Spacing = 2 };
    private readonly Grid shellBody = new();
    private Panels left = null!;
    private readonly OutputMeter meter = new();
    private TimelineView timeline = null!;

    private static ScrollViewer ListPanel(Control contents) => new()
    {
        Content = contents, Padding = new Thickness(10),
        HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
    };

    private void BuildLayout()
    {
        var inspector = new StackPanel
        {
            Spacing = 12,
            Children =
            {
                effectStack, Field(Labels.Name, title), Row(Field(Labels.Width, width), Field(Labels.Height, height)),
                Row(Field(Labels.Numerator, numerator), Field(Labels.Denominator, denominator)), interlaced,
                Row(ActionButton(Labels.Create, Create), apply),
                ActionButton(Labels.Discard, () => ResetSequenceFields(selected ?? DefaultFormat))
            }
        };
        var project = new StackPanel
        {
            Spacing = 10,
            Children = { Row(ActionButton(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"),
                ActionButton(Labels.SaveCopy, () => Pick(Operation.Save), "Ctrl+Shift+S")), createCameras, rows }
        };
        var historyPanel = new StackPanel { Spacing = 8, Children = { Row(undo, redo), history } };
        var cameraPanel = BuildCameras();
        left = new Panels((Labels.Source, sourceViewer), (Labels.Project, ListPanel(project)), (Labels.Cameras, cameraPanel), (Labels.Effects, ListPanel(EffectLibrary())));
        left.Changed += index =>
        {
            camerasVisible = index == 2;
            ResetCameras();
            if (camerasVisible) ScheduleCameras();
        };
        transport.LevelsChanged += meter.Set;
        var center = new Panels((Labels.Timeline, sequenceViewer));
        var monitors = new DockPanel();
        DockPanel.SetDock(meter, Dock.Right);
        monitors.Children.Add(meter);
        monitors.Children.Add(center);
        inspectorScroll = ListPanel(inspector);
        right = new Panels((Labels.Properties, inspectorScroll), (Labels.History, ListPanel(historyPanel)),
            (Labels.Captions, BuildCaptions()), (Labels.Ai, BuildAssistant()));
        var top = new Grid { ColumnDefinitions = new("22*,51*,27*"), ColumnSpacing = 4 };
        Grid.SetColumn(monitors, 1);
        Grid.SetColumn(right, 2);
        top.Children.Add(left);
        top.Children.Add(monitors);
        top.Children.Add(right);
        addTitle = ActionButton(Labels.AddTextClip, () => TextDialog(null, ""));
        addVideo = ActionButton(Labels.NewVideo, () => AddTrack(TrackMedia.Video));
        addAudio = ActionButton(Labels.NewAudio, () => AddTrack(TrackMedia.Audio));
        split = ActionButton(Labels.Split, SplitTargets, "Ctrl+K");
        timeline = new(document, frame => sequenceViewer.Seek(frame), addVideo, addAudio, addCaptionTrack, split, addTitle);
        timeline.EditTitle += OpenTitle;
        timeline.OpenCue += id => Try(() => OpenCaption(id));
        timeline.Inspect += id => Try(() => Inspect(id));
        timeline.CommitTrim += (plan, frame) => Try(() => Change(() => document.Trim(plan, frame)));
        timeline.DeleteClips += (seq, ids) => Try(() => Change(() => document.DeleteClips(seq, ids)));
        timeline.CommitMove += (plan, delta) => Try(() => Change(() => document.Move(plan, delta)));
        timeline.MoveError += message => status.Text = message;
        timeline.SwitchTrack += (track, control, value) =>
            Try(() => Change(() => document.SetTrack(track, control, value)));
        sequenceViewer.PositionChanged += timeline.MoveTo;
        sequenceViewer.PositionChanged += frame =>
        {
            if (selected is { } seq)
                EditorSession.PublishOpenFxTime(frame * (double)seq.FrameRate.Denominator /
                    seq.FrameRate.Numerator, pluginDuration);
        };
        sequenceViewer.PositionChanged += _ => ScheduleCameras();
        graphScroll = ListPanel(nodeCanvas);
        lower = new Panels((Labels.Tracks, timeline), (Labels.Nodes, graphScroll));
        Grid.SetRow(lower, 1);
        shellBody.Children.Clear();
        shellBody.RowDefinitions = new("53*,47*");
        shellBody.RowSpacing = 5;
        shellBody.Children.Add(top);
        shellBody.Children.Add(lower);
    }

    private void UpdateHistory()
    {
        history.Children.Clear();
        long current = EditHistory.Position;
        long count = EditHistory.Count;
        history.Children.Add(new TextBlock { Text = $"{current} / {count}" });
        // Keep native command lookups bounded on long projects.
        long first = Math.Max(0, Math.Min(current - 50, count - 100));
        for (long i = first; i < Math.Min(first + 100, count); i++)
            history.Children.Add(new TextBlock
            {
                Text = $"{i + 1}    {EditHistory.Name(i)}", Padding = new Thickness(5),
                Background = i + 1 == current ? Panels.Accent : Brushes.Transparent,
                Opacity = i < current ? 1 : .55
            });
    }
}
