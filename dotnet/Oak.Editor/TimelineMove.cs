using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class TimelineView
{
    private readonly Cursor trimCursor = new(StandardCursorType.SizeWestEast);
    private readonly ToggleButton magnet = new() { Content = Labels.Snap, IsChecked = true };
    private readonly Canvas preview = new() { IsHitTestVisible = false };
    private readonly Dictionary<ulong, Button> clipButtons = [];
    private readonly HashSet<ulong> selectedClips = [];
    private sealed record Drag(IPointer Pointer, Point Origin, ClipMove Plan, long First, bool Additive, long Anchor, long Tolerance, ClipTrim? Trim);
    private Drag? drag;
    private bool moved;
    private long? previewDelta;
    internal event Action<ulong?>? Inspect;
    internal event Func<ulong, bool>? EditTitle;
    internal event Action<ClipMove, long>? CommitMove;
    internal event Action<ClipTrim, long>? CommitTrim;
    internal event Action<string>? MoveError;
    internal int SelectedClipCount => selectedClips.Count;
    internal int PreviewCount => preview.Children.Count;

    private void InitializeDrag()
    {
        ToolTip.SetTip(magnet, Labels.SnapHint);
        AutomationProperties.SetName(magnet, Labels.SnapHint);
        lanes.PointerMoved += (_, e) =>
        {
            if (drag is not { } d || d.Pointer != e.Pointer) return;
            e.Handled = true;
            previewDelta = DrawMove(d, e.GetPosition(lanes));
        };
        lanes.PointerReleased += (_, e) =>
        {
            if (drag is not { } d || d.Pointer != e.Pointer || e.InitialPressMouseButton != MouseButton.Left) return;
            e.Handled = true;
            var delta = previewDelta;
            CancelDrag();
            if (!moved)
            {
                if (!d.Additive) seek(d.First);
            }
            else if (delta == null) MoveError?.Invoke(Labels.Occupied);
            else if (delta != 0)
            {
                if (d.Trim is { } trim) CommitTrim?.Invoke(trim, trim.Original + delta.Value);
                else CommitMove?.Invoke(d.Plan, delta.Value);
            }
        };
        lanes.PointerCaptureLost += (_, e) =>
        {
            if (drag?.Pointer == e.Pointer) CancelDrag();
        };
        DetachedFromVisualTree += (_, _) => CancelDrag();
    }

    internal bool CancelDrag()
    {
        if (drag is not { } d) return false;
        drag = null;
        preview.Children.Clear();
        if (d.Pointer.Captured == lanes) d.Pointer.Capture(null);
        return true;
    }

    private void PaintSelection()
    {
        foreach (var (id, button) in clipButtons)
            button.BorderBrush = selectedClips.Contains(id) ? Brushes.White : Brushes.Transparent;
    }

    private void WireMove(ProjectDocument project, Button button, ulong id, long first)
    {
        clipButtons[id] = button;
        bool? Edge(double x) => button.Width < 20 ? null : x < 6 ? true : x >= button.Width - 6 ? false : null;
        button.PointerMoved += (_, e) =>
            button.Cursor = Edge(e.GetPosition(button).X).HasValue ? trimCursor : null;
        ToolTip.SetTip(button, $"{ToolTip.GetTip(button)}\n{Labels.TrimHint}");
        button.BorderThickness = new Thickness(2);
        button.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (current is not ulong seq || drag != null || !e.GetCurrentPoint(lanes).Properties.IsLeftButtonPressed)
                return;
            bool additive = (e.KeyModifiers & (KeyModifiers.Control | KeyModifiers.Shift)) != 0;
            if (!additive && e.ClickCount == 2 && EditTitle?.Invoke(id) == true)
            {
                e.Handled = true;
                return;
            }
            var edge = additive ? null : Edge(e.GetPosition(button).X);
            try
            {
                var trim = edge is bool head ? project.PlanTrim(seq, id, head) : null;
                var plan = project.PlanMove(seq, [id]);
                var group = plan.Moving.Select(item => item.Id);
                if (additive && selectedClips.Contains(id))
                {
                    selectedClips.ExceptWith(group);
                    Inspect?.Invoke(null);
                    PaintSelection();
                    e.Handled = true;
                    return;
                }
                if (trim != null || (!additive && !selectedClips.Contains(id))) selectedClips.Clear();
                selectedClips.UnionWith(group);
                if (selectedClips.Count > plan.Moving.Count) plan = project.PlanMove(seq, selectedClips);
                PaintSelection();
                e.Handled = true;
                Inspect?.Invoke(id);
                button.Focus();
                moved = false;
                previewDelta = null;
                e.Pointer.Capture(lanes);
                drag = new(e.Pointer, e.GetPosition(lanes), plan, first, additive, frame,
                    magnet.IsChecked == true ? (long)(7d * rate.Numerator / (pixelsPerSecond * rate.Denominator)) : 0, trim);
            }
            catch (Exception error) when (error is InvalidOperationException or OverflowException)
            {
                selectedClips.Clear();
                Inspect?.Invoke(null);
                PaintSelection();
                MoveError?.Invoke(edge.HasValue ? Labels.CannotTrim : Labels.CannotMove);
            }
        }, RoutingStrategies.Tunnel);
    }

    private long? DrawMove(Drag d, Point point)
    {
        double dx = point.X - d.Origin.X;
        if (!moved && Math.Abs(dx) < 4) return 0;
        moved = true;
        double unit = pixelsPerSecond * rate.Denominator / rate.Numerator;
        long requested = (long)Math.Round(dx / unit, MidpointRounding.AwayFromZero);
        long? delta = d.Trim is { } trim
            ? trim.Preview((long)Int128.Clamp((Int128)trim.Original + requested, 0, long.MaxValue),
                d.Anchor, d.Tolerance) - trim.Original
            : d.Plan.Preview(requested, d.Anchor, d.Tolerance);
        if (preview.Children.Count == 0)
            foreach (var block in d.Plan.Moving)
            {
                var button = clipButtons[block.Id];
                var ghost = new Border
                {
                    Width = button.Width, Height = button.Height, Opacity = .65,
                    BorderThickness = new Thickness(2), BorderBrush = Brushes.White
                };
                Canvas.SetTop(ghost, Canvas.GetTop(button));
                preview.Children.Add(ghost);
            }
        for (int i = 0; i < d.Plan.Moving.Count; i++)
        {
            var button = clipButtons[d.Plan.Moving[i].Id];
            var ghost = (Border)preview.Children[i];
            ghost.Background = delta.HasValue ? Brushes.DodgerBlue : Brushes.IndianRed;
            double shift = (delta ?? requested) * unit;
            if (d.Trim != null)
                ghost.Width = Math.Max(1, button.Width + (d.Trim.Head ? -shift : shift));
            Canvas.SetLeft(ghost, Canvas.GetLeft(button) + (d.Trim?.Head == false ? 0 : shift));
        }
        return delta;
    }
}
