using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal static class TransitionLabels
{
    internal static string Name(TransitionStyle style) => Labels.Translate("transition." + style, style switch
    {
        TransitionStyle.CrossDissolve => Labels.Chinese ? "交叉溶解" : "Cross dissolve",
        TransitionStyle.Fade => Labels.Chinese ? "淡入淡出" : "Fade",
        TransitionStyle.Wipe => Labels.Chinese ? "擦除" : "Wipe",
        TransitionStyle.Slide => Labels.Chinese ? "滑入" : "Slide",
        TransitionStyle.DipToWhite => Labels.Chinese ? "白场过渡" : "Dip to white",
        TransitionStyle.Iris => Labels.Chinese ? "圆形划像" : "Iris",
        TransitionStyle.Push => Labels.Chinese ? "推移" : "Push",
        TransitionStyle.Zoom => Labels.Chinese ? "缩放" : "Zoom",
        _ => style.ToString()
    });
}

internal sealed partial class TimelineView
{
    private readonly Dictionary<ulong, Button> transitionButtons = [];
    internal ulong? SelectedTransition { get; private set; }
    internal Action<ulong>? RemoveTransition;
    internal Func<ulong, ContextMenu>? TransitionMenu;

    private void ResetTransitionButtons(ulong? sequenceId, IReadOnlyList<TimelineTrack> tracks)
    {
        transitionButtons.Clear();
        if (sequenceId != current || !tracks.SelectMany(t => t.Blocks).Any(b => b.Transition != null && b.Id == SelectedTransition))
            SelectedTransition = null;
    }

    internal void SelectTransition(ulong id)
    {
        if (!transitionButtons.ContainsKey(id)) return;
        selectedClips.Clear();
        PrimaryClip = null;
        ClearCueSelection();
        SelectedTransition = id;
        PaintSelection();
        Inspect?.Invoke(null);
    }

    private void DrawTransition(TimelineTrack track, TimelineBlock block, double y)
    {
        if (block.Transition is not { } info) return;
        double left = X(block.Start), width = X(block.End) - left;
        if (width <= 0) return;
        string name = TransitionLabels.Name(info.Style);
        string text = $"{name} · {X(info.Left) / pixelsPerSecond + X(info.Right) / pixelsPerSecond:0.###} s";
        var control = new Button
        {
            Background = Brush.Parse("#965C25"), Foreground = Brushes.White,
            MinWidth = 0, MinHeight = 0, Width = Math.Max(6, width), Height = Math.Min(RowHeight - 2, 23),
            Padding = new Thickness(1, 0), ClipToBounds = true, BorderThickness = new Thickness(2),
            Content = new TextBlock { Text = (info.Previous == 0 ? "◢ " : info.Next == 0 ? "◣ " : "⋈ ") + name,
                TextTrimming = TextTrimming.CharacterEllipsis, FontSize = 11 }
        };
        ToolTip.SetTip(control, text);
        AutomationProperties.SetName(control, text);
        control.Resources["ButtonBackgroundPointerOver"] = Brush.Parse("#B5702E");
        control.Click += (_, _) => SelectTransition(block.Id);
        control.PointerPressed += (_, e) =>
        {
            if (e.GetCurrentPoint(control).Properties.IsRightButtonPressed) SelectTransition(block.Id);
        };
        if (!track.Locked && track.Media == TrackMedia.Video) control.ContextMenu = TransitionMenu?.Invoke(block.Id);
        control.Tag = ("transition", block.Id);
        Canvas.SetTop(control, y + 1);
        Canvas.SetLeft(control, left);
        lanes.Children.Add(control);
        transitionButtons.Add(block.Id, control);
    }
}

internal sealed partial class Workspace
{
    private string RemoveTransitionLabel => Labels.Translate("transition.Remove", Local("移除转场", "Remove transition"));

    private void RemoveTimelineTransition(ulong id) =>
        Change(() => document.EditTransition(ActiveSequence.Id, id, null));

    // Choose the nearest edge. Two touching clips share a centered transition;
    // an exposed edge receives a single-sided fade against the background.
    private void AddTimelineTransition(ulong clip, bool head, TransitionStyle style)
    {
        var seq = ActiveSequence;
        var lane = document.Tracks(seq.Id).Single(t => !t.Locked && t.Media == TrackMedia.Video &&
            t.Blocks.Any(b => b.Id == clip && b.IsClip));
        var block = lane.Blocks.Single(b => b.Id == clip);
        if (lane.Blocks.FirstOrDefault(b => b.Transition is { } info &&
            (head ? info.Next : info.Previous) == clip) is { } existing)
        {
            timeline.SelectTransition(existing.Id);
            return;
        }
        static bool Equal(Rational a, Rational b) => (Int128)a.Numerator * b.Denominator == (Int128)b.Numerator * a.Denominator;
        var neighbor = lane.Blocks.SingleOrDefault(b => b.IsClip && b.Id != clip &&
            (head ? Equal(b.End, block.Start) : Equal(b.Start, block.End)));
        var rate = seq.FrameRate;
        long Length(TimelineBlock b) => FrameTime.Count(b.End, rate) - FrameTime.Count(b.Start, rate);
        long max = neighbor == null ? Length(block) : Math.Min(Length(block), Length(neighbor));
        long frames = Math.Clamp((long)decimal.Round(preferences.TransitionSeconds * rate.Numerator /
            (rate.Denominator * (neighbor == null ? 1m : 2m)), MidpointRounding.AwayFromZero), 1, max);
        ulong id = 0;
        Change(() => id = document.AddTransition(seq.Id, head ? neighbor?.Id ?? 0 : clip,
            head ? clip : neighbor?.Id ?? 0, new Rational(checked(frames * rate.Denominator), rate.Numerator), style));
        timeline.SelectTransition(id);
    }

    private void PopulateTransitionMenu(MenuItem menu)
    {
        foreach (bool head in new[] { true, false })
        {
            var edge = new MenuItem { Header = head ? Labels.Translate("transition.Start", Local("片头", "Start")) : Labels.Translate("transition.End", Local("片尾", "End")) };
            foreach (var style in Enum.GetValues<TransitionStyle>())
                edge.Items.Add(Item(TransitionLabels.Name(style), () =>
                {
                    if (timeline.PrimaryClip is { } clip) AddTimelineTransition(clip, head, style);
                }));
            menu.Items.Add(edge);
        }
    }

    private bool InspectTransition()
    {
        if (timeline.SelectedTransition is not ulong id || selected is not { } seq) return false;
        var lane = document.Tracks(seq.Id).SingleOrDefault(t => t.Blocks.Any(b => b.Id == id && b.Transition != null));
        if (lane == null || lane.Blocks.Single(b => b.Id == id).Transition is not { } info) return false;
        effectStack.Children.Add(new TextBlock { Text = Labels.Translate("node.transition.name", Local("转场", "Transition")), FontWeight = FontWeight.Bold });
        bool editable = !lane.Locked && lane.Media == TrackMedia.Video;
        var styles = new ComboBox { Tag = "transition.type", ItemsSource = Enum.GetValues<TransitionStyle>().Select(TransitionLabels.Name).ToArray(),
            SelectedIndex = (int)info.Style, IsEnabled = editable };
        effectStack.Children.Add(Field(Labels.Translate("node.transition.input.type_in", Local("类型", "Type")), styles));
        void Apply(TransitionInfo next) => Try(() =>
        {
            if (timeline.SelectedTransition == id && ActiveSequence.Id == seq.Id && next != info)
                Change(() => document.EditTransition(seq.Id, id, next));
        });
        styles.SelectionChanged += (_, _) =>
        {
            if (styles.SelectedIndex >= 0) Apply(info with { Style = (TransitionStyle)styles.SelectedIndex });
        };
        void WidthField(bool left, Rational value, string caption)
        {
            var rate = seq.FrameRate;
            decimal seconds = (decimal)value.Numerator / value.Denominator;
            decimal frameSeconds = (decimal)rate.Denominator / rate.Numerator;
            var source = lane.Blocks.SingleOrDefault(b => b.Id == (left ? info.Previous : info.Next));
            decimal limit = source == null ? seconds : (decimal)source.End.Numerator / source.End.Denominator -
                (decimal)source.Start.Numerator / source.Start.Denominator;
            var field = new NumericUpDown { Increment = frameSeconds, Minimum = Math.Min(frameSeconds, seconds),
                Maximum = Math.Max(limit, seconds), Value = seconds, FormatString = "0.####", IsEnabled = editable, Width = 150 };
            effectStack.Children.Add(Field(caption, field));
            field.ValueChanged += (_, _) =>
            {
                if (field.Value is not decimal duration || duration == seconds) return;
                long frames = Math.Max(1, (long)decimal.Round(duration * rate.Numerator / rate.Denominator, MidpointRounding.AwayFromZero));
                var width = new Rational(checked(frames * rate.Denominator), rate.Numerator);
                Apply(left ? info with { Left = width } : info with { Right = width });
            };
        }
        if (info.Previous != 0) WidthField(true, info.Left, Labels.Translate("transition.Before", Local("前段时长（秒）", "Before cut (s)")));
        if (info.Next != 0) WidthField(false, info.Right, Labels.Translate("transition.After", Local("后段时长（秒）", "After cut (s)")));
        var remove = ActionButton(RemoveTransitionLabel, () => RemoveTimelineTransition(id));
        remove.IsEnabled = editable;
        effectStack.Children.Add(remove);
        return true;
    }
}
