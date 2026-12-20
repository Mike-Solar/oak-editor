using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Layout;
using Quercus;

internal sealed partial class TimelineView
{
    private readonly Dictionary<ulong, HashSet<ulong>> selections = [];
    private HashSet<ulong> targets = [];
    internal event Action<ulong, TrackSwitch, bool>? SwitchTrack;

    private HashSet<ulong> TargetsFor(ulong sequence)
    {
        if (!selections.TryGetValue(sequence, out var set)) selections[sequence] = set = [];
        return set;
    }

    internal IReadOnlySet<ulong> Targets => targets;
    internal IReadOnlySet<ulong> SplitSelection(Rational time)
    {
        IReadOnlySet<ulong> requested = targets.Count > 0 ? targets : snapshot.Select(t => t.Id).ToHashSet();
        var hits = EditorSession.TargetClips(snapshot, requested, time).ToHashSet();
        if (targets.Count == 0) hits.IntersectWith(selectedClips);
        return snapshot.Where(t => t.Blocks.Any(b => hits.Contains(b.Id))).Select(t => t.Id).ToHashSet();
    }

    private Control Header(TimelineTrack track, string name)
    {
        if (track.Media == TrackMedia.Subtitle)
            return new TextBlock { Text = name, Height = RowHeight, Padding = new Thickness(10, 16) };
        var row = new StackPanel
        {
            Height = RowHeight, Orientation = Orientation.Horizontal, Spacing = 3, Margin = new Thickness(5, 0)
        };
        void Add(string text, string hint, bool state, TrackSwitch? control)
        {
            var button = new ToggleButton
            {
                Content = text, IsChecked = state, Width = control == null ? 42 : 31, Height = 26,
                Padding = new Thickness(0), HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalAlignment = VerticalAlignment.Center
            };
            AutomationProperties.SetName(button, $"{name} · {hint}");
            ToolTip.SetTip(button, hint);
            button.Click += (_, _) =>
            {
                bool enabled = button.IsChecked == true;
                if (control is { } flag)
                {
                    // The next snapshot reflects a successful edit. Keep the old state on failure.
                    button.IsChecked = state;
                    SwitchTrack?.Invoke(track.Id, flag, flag == TrackSwitch.Muted && track.Media == TrackMedia.Video ? !enabled : enabled);
                }
                else if (enabled) targets.Add(track.Id);
                else targets.Remove(track.Id);
            };
            row.Children.Add(button);
        }
        Add(name, Labels.Target, targets.Contains(track.Id), null);
        Add("L", Labels.Lock, track.Locked, TrackSwitch.Locked);
        if (track.Media == TrackMedia.Audio)
        {
            Add("M", Labels.Mute, track.Muted, TrackSwitch.Muted);
            Add("S", Labels.Solo, track.Solo, TrackSwitch.Solo);
        }
        else Add("V", Labels.VideoOutput, !track.Muted, TrackSwitch.Muted);
        return row;
    }
}

internal sealed partial class Workspace
{
    private Button addVideo = null!, addAudio = null!, split = null!;

    private void AddTrack(TrackMedia kind)
    {
        if (selected is { } seq) Change(() => document.AddTrack(seq.Id, kind));
    }

    private void SplitTargets()
    {
        if (selected is not { } seq) return;
        long frame = transport.Active == sequenceViewer ? transport.ClockFrame : sequenceViewer.Position;
        var targets = timeline.SplitSelection(SequenceTime(seq, frame));
        if (targets.Count == 0)
        {
            status.Text = Labels.NothingToSplit;
            return;
        }
        Change(() => document.Split(seq.Id, targets, frame));
        sequenceViewer.Seek(frame);
    }
}
