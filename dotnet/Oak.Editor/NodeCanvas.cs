using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Controls.Shapes;
using Quercus;

internal sealed partial class Workspace
{
    private void DrawGraph(EffectGraph view, Dictionary<ulong, GraphNode> nodes)
    {
        const double stride = 310, width = 210, top = 58;
        var output = new Dictionary<ulong, Point>();
        var inputs = new Dictionary<(ulong, string), Point>();
        var order = view.Chain.Append(view.Clip).Concat(view.Nodes.Select(n => n.Id)).Distinct().ToArray();
        nodeCanvas.Width = Math.Max(nodeCanvas.Width, stride * order.Length + 24);
        void Place(Control c, double x, double y)
        {
            Canvas.SetLeft(c, x);
            Canvas.SetTop(c, y);
            nodeCanvas.Children.Add(c);
        }
        void AddMixer(string label, string type, double x)
        {
            var add = ActionButton("+ " + label, () => Change(() => document.AddMixNode(view, type)));
            add.Tag = type;
            add.IsEnabled = !view.Locked;
            Place(add, x, 8);
        }
        AddMixer(Labels.Dissolve, EditorSession.Dissolve, 16);
        AddMixer(Labels.KeyMix, EditorSession.KeyMix, 128);
        Place(new TextBlock { Text = Labels.ConnectHint }, 254, 14);
        for (int i = 0; i < order.Length; i++)
        {
            var node = nodes[order[i]];
            double x = i * stride + 24;
            var ports = node.Inputs.Where(p => p.Connectable).ToArray();
            double height = 92 + ports.Length * 32;
            nodeCanvas.Height = Math.Max(nodeCanvas.Height, top + height + 75);
            Place(new Border
            {
                Background = Brush.Parse("#30343A"), BorderBrush = node.Enabled ? Panels.Accent : Brushes.Gray,
                BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Width = width, Height = height
            }, x, top);
            var tint = node.Id == view.Clip ? "#305673" : view.OffStack.Contains(node.Id) ? "#514853" : "#34564D";
            Place(new Border { Background = Brush.Parse(tint), Width = width - 2, Height = 30,
                CornerRadius = new CornerRadius(4, 4, 0, 0), IsHitTestVisible = false }, x + 1, top + 1);
            var name = new TextBlock { Text = node.Label, Width = width - 28, TextTrimming = TextTrimming.CharacterEllipsis };
            ToolTip.SetTip(name, node.Type);
            if (parameterTargets.ContainsKey(node.Id))
            {
                var jump = ActionButton(node.Label + "  ↗", () => JumpToParameters(node.Id), Labels.EditParameters);
                jump.Background = Brushes.Transparent;
                jump.Tag = ("parameters", node.Id);
                jump.MaxWidth = width - 16;
                jump.Height = 26;
                jump.Padding = new Thickness(4, 0);
                Place(jump, x + 8, top + 4);
            }
            else Place(name, x + 14, top + 10);
            if (node.HasOutput && node.Id != view.Clip)
            {
                var port = new Button { Content = "▶", Width = 32, Height = 28,
                    Padding = new Thickness(5), IsEnabled = !view.Locked };
                port.Tag = node.Id;
                ToolTip.SetTip(port, Labels.OutputPort);
                port.Click += (_, _) =>
                {
                    if (outputButton != null) outputButton.ClearValue(BackgroundProperty);
                    outputNode = outputNode == node.Id ? null : node.Id;
                    outputButton = outputNode == null ? null : port;
                    if (outputButton != null) port.Background = Panels.Accent;
                };
                output[node.Id] = new(x + width, top + 48);
                Place(port, x + width - 32, top + 34);
            }
            for (int j = 0; j < ports.Length; j++)
            {
                var socket = ports[j];
                double y = top + 34 + j * 32;
                var port = ActionButton("◀ " + socket.Label, () =>
                {
                    if (outputNode is not ulong from) throw new InvalidOperationException(Labels.ConnectHint);
                    Change(() => document.Connect(view, from, node.Id, socket.Id));
                }, Labels.InputPort);
                port.Tag = (node.Id, socket.Id);
                port.IsEnabled = !view.Locked;
                port.MaxWidth = width - 45;
                port.Height = 28;
                port.Padding = new Thickness(5, 2);
                inputs[(node.Id, socket.Id)] = new(x, y + 14);
                Place(port, x, y);
            }
            if (view.Effects.Contains(node.Id) || (node.CanStack && view.OffStack.Contains(node.Id)))
                Place(EffectActions(view, node), x + 10, top + height - 40);
            else if (node.Type is EditorSession.Dissolve or EditorSession.KeyMix && view.OffStack.Contains(node.Id))
                Place(RemoveMixer(view, node), x + 10, top + height - 40);
        }
        int routed = 0;
        foreach (var edge in view.Edges)
        {
            if (!output.TryGetValue(edge.From, out var a) || !inputs.TryGetValue((edge.To, edge.Input), out var b))
                continue;
            void Wire(Point start, Point end)
            {
                var line = new Line { StartPoint = start, EndPoint = end, Stroke = Panels.Accent,
                    StrokeThickness = 2, IsHitTestVisible = false };
                nodeCanvas.Children.Insert(0, line);
            }
            Point middle;
            if (b.X > a.X && b.X - a.X < stride)
            {
                var segment = new BezierSegment
                {
                    Point1 = new Point(a.X + (b.X - a.X) * .55, a.Y),
                    Point2 = new Point(b.X - (b.X - a.X) * .55, b.Y), Point3 = b
                };
                var figure = new PathFigure { StartPoint = a, IsClosed = false, Segments = new() { segment } };
                nodeCanvas.Children.Insert(0, new Avalonia.Controls.Shapes.Path
                {
                    Data = new PathGeometry { Figures = new() { figure } },
                    Stroke = Panels.Accent, StrokeThickness = 2, IsHitTestVisible = false
                });
                middle = new((a.X + b.X) / 2, (a.Y + b.Y) / 2);
            }
            else
            {
                double y = nodeCanvas.Height - 40 + 36 * routed++;
                Point from = new(a.X + 18, a.Y), to = new(b.X - 18, b.Y);
                Point start = new(from.X, y), end = new(to.X, y);
                Wire(a, from);
                Wire(from, start);
                Wire(start, end);
                Wire(end, to);
                Wire(to, b);
                middle = new((start.X + end.X) / 2, y);
            }
            var cut = ActionButton("×", () => Change(() => document.Disconnect(view, edge)), Labels.Disconnect);
            cut.Tag = edge;
            cut.IsEnabled = !view.Locked && !edge.Synthetic && edge.Element == -1;
            cut.Width = cut.Height = 26;
            cut.Padding = new Thickness(7, 1);
            Place(cut, middle.X - 13, middle.Y - 13);
        }
        nodeCanvas.Height += routed * 36;
    }
}
