using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private readonly StackPanel effectLibrary = new() { Spacing = 4 };
    private readonly StackPanel effectStack = new() { Spacing = 6 };
    private readonly Canvas nodeCanvas = new() { Background = Brush.Parse("#191B1E") };
    private Panels lower = null!;
    private ulong? inspectedClip;
    private EffectGraph? graph;
    private Button? outputButton;
    private ulong? outputNode;

    private void Inspect(ulong? id)
    {
        inspectedClip = id;
        RefreshGraph();
        if (graph != null) right.Select(0);
    }

    private void RefreshGraph()
    {
        graph = null;
        outputNode = null;
        outputButton = null;
        effectStack.Children.Clear();
        parameterTargets.Clear();
        nodeCanvas.Children.Clear();
        nodeCanvas.Width = 800;
        nodeCanvas.Height = 240;
        if (selected is { } seq && inspectedClip is ulong clip &&
            document.Tracks(seq.Id).Any(t => t.Media == TrackMedia.Video && t.Blocks.Any(b => b.IsClip && b.Id == clip)))
            graph = document.Graph(seq.Id, clip);
        else inspectedClip = null;

        foreach (var b in effectLibrary.Children.OfType<Button>()) b.IsEnabled = graph is { Locked: false };
        if (graph is not { } view)
        {
            nodeCanvas.Children.Add(new TextBlock { Text = Labels.ChooseClip, Margin = new Thickness(20) });
            return;
        }
        var nodes = view.Nodes.ToDictionary(n => n.Id);
        effectStack.Children.Add(new TextBlock { Text = nodes[view.Clip].Label, FontWeight = FontWeight.Bold });
        foreach (var id in view.Effects)
        {
            var node = nodes[id];
            effectStack.Children.Add(new TextBlock { Text = node.Label });
            effectStack.Children.Add(EffectActions(view, node));
            AddParameters(view, node);
        }
        var add = ActionButton("+ " + Labels.AddEffect, () => left.Select(3));
        add.IsEnabled = !view.Locked;
        effectStack.Children.Add(add);
        DrawGraph(view, nodes);
    }

    private StackPanel EffectActions(EffectGraph view, GraphNode node)
    {
        int index = view.Effects.ToList().IndexOf(node.Id);
        Button Action(string glyph, string hint, EditOperation op, int destination = 0)
        {
            var b = ActionButton(glyph, () => Change(() =>
                document.ChangeEffect(view, node.Id, op, destination, !node.Enabled)), hint);
            Avalonia.Automation.AutomationProperties.SetName(b, hint);
            b.IsEnabled = !view.Locked && destination >= 0 && destination < view.Effects.Count;
            b.Padding = new Thickness(8, 2);
            return b;
        }
        return Row(Action(node.Enabled ? "●" : "○", node.Enabled ? Labels.Bypass : Labels.Activate, EditOperation.EffectSetEnabled),
            Action("↑", Labels.Earlier, EditOperation.EffectMove, index - 1),
            Action("↓", Labels.Later, EditOperation.EffectMove, index + 1),
            Action("×", Labels.DeleteEffect, EditOperation.EffectRemove));
    }

    private StackPanel EffectLibrary()
    {
        foreach (var type in EditorSession.VideoEffects().OrderBy(e => e.Name))
        {
            void Insert()
            {
                if (graph is not { Locked: false } view) throw new InvalidOperationException(Labels.ChooseClip);
                Change(() => document.InsertEffect(view, type.Id));
            }
            var button = ActionButton(type.Name, Insert, Labels.AddEffect);
            button.Tag = type.Id;
            button.HorizontalAlignment = HorizontalAlignment.Stretch;
            Point? origin = null;
            button.AddHandler(PointerPressedEvent, (_, e) =>
            {
                if (e.GetCurrentPoint(this).Properties.IsLeftButtonPressed) origin = e.GetPosition(this);
            }, RoutingStrategies.Tunnel);
            button.AddHandler(PointerReleasedEvent, (_, e) =>
            {
                var start = origin;
                origin = null;
                if (start == null || e.InitialPressMouseButton != MouseButton.Left ||
                    ((Vector)(e.GetPosition(this) - start.Value)).Length < 5) return;
                var hit = this.InputHitTest(e.GetPosition(this)) as Visual;
                if (hit == null) return;
                if (InPanel(hit, inspectorScroll) || InPanel(hit, graphScroll)) Try(Insert);
            }, RoutingStrategies.Tunnel);
            effectLibrary.Children.Add(button);
        }
        return effectLibrary;
    }

    private ScrollViewer inspectorScroll = null!, graphScroll = null!;
    private static bool InPanel(Visual hit, Visual parent) =>
        hit == parent || Avalonia.VisualTree.VisualExtensions.GetVisualAncestors(hit).Contains(parent);
}
