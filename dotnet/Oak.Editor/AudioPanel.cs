using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private void DrawAudio(AudioChain chain)
    {
        effectStack.Children.Add(new TextBlock { Text = Labels.AudioEffects, FontWeight = FontWeight.Bold });
        var strip = Row(new TextBlock { Text = Labels.AudioEffects });
        Canvas.SetLeft(strip, 16);
        Canvas.SetTop(strip, 40);
        nodeCanvas.Children.Add(strip);
        nodeCanvas.Width = Math.Max(nodeCanvas.Width, 240 + chain.Effects.Count * 230);
        for (int i = 0; i < chain.Effects.Count; i++)
        {
            int index = i;
            var effect = chain.Effects[i];
            string title = Labels.AudioName(effect.Type);
            StackPanel Actions()
            {
                var toggle = ActionButton(effect.Enabled ? "●" : "○",
                    () => Change(() => document.EnableAudio(chain, index, !effect.Enabled)),
                    effect.Enabled ? Labels.Bypass : Labels.Activate);
                var delete = ActionButton("×", () => Change(() => document.RemoveAudio(chain, index)), Labels.DeleteEffect);
                Button Move(string text, int to, string hint)
                {
                    var button = ActionButton(text, () => Change(() => document.MoveAudio(chain, index, to)), hint);
                    button.IsEnabled = to >= 0 && to < chain.Effects.Count;
                    return button;
                }
                var actions = Row(toggle, Move("↑", index - 1, Labels.Earlier), Move("↓", index + 1, Labels.Later), delete);
                foreach (var button in actions.Children.OfType<Button>()) button.Padding = new Thickness(6, 2);
                actions.IsEnabled = !chain.Locked;
                return actions;
            }
            effectStack.Children.Add(new TextBlock { Text = title });
            effectStack.Children.Add(Actions());
            foreach (var control in AudioChain.Controls(effect.Type))
            {
                var box = new TextBox { Width = 120, Text = effect.Values[control.Id].ToString("R", CultureInfo.InvariantCulture) };
                string label = Labels.AudioName(control.Id);
                ToolTip.SetTip(box, FormattableString.Invariant($"{label} [{control.Minimum}, {control.Maximum}]"));
                AutomationProperties.SetName(box, label);
                parameterTargets.TryAdd((ulong)i, box);
                double Value()
                {
                    double value = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                    control.Validate(value);
                    return value;
                }
                var apply = ActionButton("✓", () =>
                {
                    var value = Value();
                    Change(() => document.SetAudioValue(chain, index, control.Id, value));
                }, Labels.Apply);
                apply.IsEnabled = effect.Keys.Count == 0;
                var field = Field(label, Row(box, apply));
                field.IsEnabled = !chain.Locked;
                effectStack.Children.Add(field);
                if (control.Id is "volume_in" or "panning_in")
                    AddKeys(effect.Keys, chain.Locked, Labels.SequenceTime, key => box.Text = key.Value,
                        (time, mode) =>
                        {
                            var value = Value();
                            Change(() => document.AudioKey(chain, index, time, value, mode));
                        }, time => Change(() => document.AudioKey(chain, index, time, null)));
            }
            strip.Children.Add(new TextBlock { Text = "→" });
            var jump = ActionButton(title + "  ↗", () => JumpToParameters((ulong)index), Labels.EditParameters);
            jump.IsEnabled = effect.Values.Count > 0;
            var card = new StackPanel { Spacing = 4, Children = { jump, Actions() } };
            strip.Children.Add(new Border
            {
                Width = 175, Background = Brush.Parse("#30343A"), Padding = new Thickness(6),
                BorderThickness = new Thickness(1), BorderBrush = effect.Enabled ? Panels.Accent : Brushes.Gray,
                Child = card
            });
        }
        var add = ActionButton("+ " + Labels.AddEffect, () => left.Select(3));
        add.IsEnabled = !chain.Locked;
        effectStack.Children.Add(add);
    }
}
