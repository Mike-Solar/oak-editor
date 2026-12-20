using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private const ulong ClipMixTarget = ulong.MaxValue;

    private StackPanel ClipMixPanel(AudioChain chain)
    {
        var panel = new StackPanel { Spacing = 4, IsEnabled = !chain.Locked };
        panel.Children.Add(new TextBlock { Text = Labels.ClipMix, FontWeight = FontWeight.Bold });
        TextBox Number(string label, double value, AudioControl range, Action<double> write, bool enabled)
        {
            var box = new TextBox { Width = 120, Text = value.ToString("R", CultureInfo.InvariantCulture) };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, FormattableString.Invariant($"{label} [{range.Minimum}, {range.Maximum}]"));
            var apply = ActionButton("✓", () =>
            {
                double v = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                range.Validate(v);
                Change(() => write(v));
            }, label);
            apply.IsEnabled = enabled;
            panel.Children.Add(Field(label, Row(box, apply)));
            return box;
        }
        var gain = Number(Labels.ClipGain, chain.Gain, AudioChain.ClipGain,
            v => document.SetClipGain(chain, v), chain.GainAutomationAvailable && chain.GainKeys.Count == 0);
        parameterTargets[ClipMixTarget] = gain;
        if (!chain.GainAutomationAvailable)
        {
            gain.IsReadOnly = true;
            panel.Children.Add(new TextBlock { Text = Labels.UpdateGain, TextWrapping = TextWrapping.Wrap });
        }
        AddKeys(chain.GainKeys, chain.Locked || !chain.GainAutomationAvailable, Labels.SequenceTime, key => gain.Text = key.Value,
            (time, mode) =>
            {
                double v = double.Parse(gain.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                AudioChain.ClipGain.Validate(v);
                Change(() => document.ClipGainKey(chain, time, v, mode));
            }, time => Change(() => document.ClipGainKey(chain, time, null)), panel);
        Number(Labels.ClipPan, chain.Pan, AudioChain.ClipPan, v => document.SetClipPan(chain, v), true);

        TextBox Fade(string label, Rational value)
        {
            var box = new TextBox { Width = 120, Text = FormattableString.Invariant($"{value.Numerator}/{value.Denominator}") };
            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, label + " · 1/2");
            panel.Children.Add(Field(label, box));
            return box;
        }
        var fadeIn = Fade(Labels.FadeIn, chain.FadeIn);
        var fadeOut = Fade(Labels.FadeOut, chain.FadeOut);
        panel.Children.Add(ActionButton(Labels.ApplyFades, () =>
        {
            var a = FadeTime.Parse(fadeIn.Text);
            var b = FadeTime.Parse(fadeOut.Text);
            Change(() => document.SetClipFades(chain, a, b));
        }, Labels.ApplyFades));
        return panel;
    }

    private StackPanel SidechainControl(AudioChain chain, int index)
    {
        var selectedTrack = chain.Effects[index].SidechainTrack;
        var choices = new List<(ulong? Id, string Label)> { (null, Labels.Accumulator) };
        foreach (var track in document.Tracks(chain.Sequence))
            if (track.Media == TrackMedia.Audio && track.Id != chain.Track)
                choices.Add((track.Id, $"A{track.Index + 1}"));
        int current = choices.FindIndex(c => c.Id == selectedTrack);
        if (current == -1)
        {
            current = choices.Count;
            choices.Add((selectedTrack, Labels.MissingSidechain));
        }
        var picker = new ComboBox
        {
            ItemsSource = choices.Select(c => c.Label).ToArray(), SelectedIndex = current,
            MaxWidth = 155, IsEnabled = !chain.Locked
        };
        AutomationProperties.SetName(picker, Labels.Sidechain);
        ToolTip.SetTip(picker, Labels.Sidechain);
        picker.SelectionChanged += (_, _) =>
        {
            int choice = picker.SelectedIndex;
            if (choice < 0 || choice == current || audioChain != chain || chain.Locked) return;
            Try(() => Change(() => document.SetSidechain(chain, index, choices[choice].Id)));
            if (audioChain == chain) picker.SelectedIndex = current;
        };
        return Field(Labels.Sidechain, picker);
    }

    private void DrawAudio(AudioChain chain)
    {
        effectStack.Children.Add(ClipMixPanel(chain));
        effectStack.Children.Add(new Separator());
        effectStack.Children.Add(new TextBlock { Text = Labels.AudioEffects, FontWeight = FontWeight.Bold });
        var strip = Row(ActionButton(Labels.ClipMix + "  ↗", () => JumpToParameters(ClipMixTarget), Labels.ClipMix));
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
            if (effect.Type == AudioEffect.Ducking) effectStack.Children.Add(SidechainControl(chain, index));
            foreach (var control in AudioChain.Controls(effect.Type))
            {
                var box = new TextBox { Width = 120, Text = effect.Values[control.Id].ToString("R", CultureInfo.InvariantCulture) };
                string label = Labels.AudioParameter(effect.Type, control.Id);
                string range = FormattableString.Invariant($"{label} [{control.Minimum}, {control.Maximum}]");
                ToolTip.SetTip(box, range);
                AutomationProperties.SetName(box, label);
                var slider = new Slider
                {
                    Width = 120, Minimum = control.Minimum, Maximum = control.Maximum,
                    Value = effect.Values[control.Id], IsEnabled = effect.Keys.Count == 0
                };
                ToolTip.SetTip(slider, range);
                AutomationProperties.SetName(slider, label);
                parameterTargets.TryAdd((ulong)i, box);
                double Value()
                {
                    double value = double.Parse(box.Text ?? "", NumberStyles.Float, CultureInfo.InvariantCulture);
                    control.Validate(value);
                    return value;
                }
                bool committing = false;
                void Commit(double value)
                {
                    if (committing || audioChain != chain || chain.Locked || effect.Keys.Count > 0 ||
                        value == effect.Values[control.Id]) return;
                    committing = true;
                    try { Change(() => document.SetAudioValue(chain, index, control.Id, value)); }
                    finally { committing = false; }
                }
                void CommitText()
                {
                    if (audioChain == chain && !chain.Locked && effect.Keys.Count == 0) Commit(Value());
                }
                box.KeyDown += (_, e) =>
                {
                    if (e.Key != Key.Enter) return;
                    e.Handled = true;
                    Try(CommitText);
                };
                box.LostFocus += (_, _) => Try(CommitText);
                slider.ValueChanged += (_, _) => box.Text = slider.Value.ToString("R", CultureInfo.InvariantCulture);
                slider.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (e.InitialPressMouseButton == MouseButton.Left) Try(() => Commit(slider.Value));
                }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
                slider.AddHandler(KeyUpEvent, (_, e) =>
                {
                    if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown)
                        Try(() => Commit(slider.Value));
                }, Avalonia.Interactivity.RoutingStrategies.Bubble, true);
                slider.LostFocus += (_, _) => Try(() => Commit(slider.Value));
                var field = Field(label, Row(box, slider));
                field.IsEnabled = !chain.Locked;
                effectStack.Children.Add(field);
                if (control.Id is "volume_in" or "panning_in")
                    AddKeys(effect.Keys, chain.Locked, Labels.SequenceTime, key =>
                    {
                        box.Text = key.Value;
                        slider.Value = double.Parse(key.Value, NumberStyles.Float, CultureInfo.InvariantCulture);
                    },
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
            if (effect.Type == AudioEffect.Ducking) card.Children.Add(SidechainControl(chain, index));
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
