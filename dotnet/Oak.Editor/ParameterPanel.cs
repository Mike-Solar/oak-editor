using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Threading;
using Quercus;

internal sealed partial class Workspace
{
    private readonly Dictionary<ulong, Control> parameterTargets = [];

    private void JumpToParameters(ulong node)
    {
        if (!parameterTargets.TryGetValue(node, out var target)) return;
        right.Select(0);
        Dispatcher.UIThread.Post(() =>
        {
            if (!target.IsEffectivelyVisible) return;
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void AddParameters(EffectGraph view, GraphNode node)
    {
        foreach (var field in document.Parameters(view, node.Id))
        {
            string label = field.Element < 0 ? field.Label : $"{field.Label} [{field.Element}]";
            var box = new TextBox { Text = field.Value, Width = 172, Tag = field.Id };
            var check = new CheckBox { IsChecked = field.Value == "1" };
            var choice = new ComboBox { ItemsSource = field.Options, Width = 172 };
            if (field.Kind == ParameterKind.Combo && int.TryParse(field.Value, out int index) &&
                index >= 0 && index < field.Options.Count) choice.SelectedIndex = index;
            Control input = field.Kind switch
            {
                ParameterKind.Boolean => check,
                ParameterKind.Combo when field.Options.Count > 0 => choice,
                _ => box
            };
            string Value() => input == check ? check.IsChecked == true ? "1" : "0" :
                input == choice ? choice.SelectedIndex.ToString() : box.Text ?? "";
            input.IsEnabled = !view.Locked;
            AutomationProperties.SetName(input, label);
            ToolTip.SetTip(input, $"{field.Id} · {field.Kind}");
            parameterTargets.TryAdd(node.Id, input);
            var applyValue = ActionButton("✓", () => Change(() =>
                document.SetParameter(view, node.Id, field, Value())), Labels.Apply);
            applyValue.IsEnabled = !view.Locked && field.Keys.Count == 0;
            effectStack.Children.Add(Field(label, Row(input, applyValue)));
            if (!field.Animatable) continue;
            var time = new TextBox { Text = "0/1", Width = 90 };
            ToolTip.SetTip(time, Labels.MediaTime);
            AutomationProperties.SetName(time, Labels.MediaTime);
            var curve = new ComboBox { ItemsSource = Labels.Curves, SelectedIndex = 1, Width = 105 };
            var write = ActionButton("◆", () =>
            {
                string[] parts = (time.Text ?? "").Split('/');
                if (parts.Length != 2 || !long.TryParse(parts[0], out long n) || n < 0 ||
                    !long.TryParse(parts[1], out long d) || d <= 0) throw new FormatException(Labels.MediaTime);
                Change(() => document.SetParameter(view, node.Id, field, Value(), new Rational(n, d),
                    (CurveMode)curve.SelectedIndex));
            }, Labels.SetKey);
            write.IsEnabled = !view.Locked;
            effectStack.Children.Add(Row(time, curve, write));
            foreach (var key in field.Keys)
            {
                string at = $"{key.Time.Numerator}/{key.Time.Denominator}";
                var read = ActionButton($"{at}   {key.Value}", () =>
                {
                    time.Text = at;
                    box.Text = key.Value;
                    check.IsChecked = key.Value == "1";
                    if (int.TryParse(key.Value, out int k) && k >= 0 && k < field.Options.Count)
                        choice.SelectedIndex = k;
                    curve.SelectedIndex = (int)key.Mode;
                });
                var delete = ActionButton("×", () => Change(() => document.RemoveKey(view, node.Id, field, key.Time)),
                    Labels.DeleteKey);
                delete.IsEnabled = !view.Locked;
                effectStack.Children.Add(Row(read, delete));
            }
        }
    }
}
