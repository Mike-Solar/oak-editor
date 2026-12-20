using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly string[] ThreeWayColorIds =
        ["shadows_color_in", "midtones_color_in", "highlights_color_in"];
    private readonly Dictionary<ulong, Control> parameterTargets = [];

    private void JumpToParameters(ulong node)
    {
        if (!parameterTargets.TryGetValue(node, out var target)) return;
        right.Select(0);
        if (expandEffect.TryGetValue(node, out var expand)) expand();
        Dispatcher.UIThread.Post(() =>
        {
            if (!target.IsEffectivelyVisible) return;
            target.BringIntoView();
            target.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void AddParameters(EffectGraph view, GraphNode node, StackPanel? group = null)
    {
        group ??= effectStack;
        var fields = document.Parameters(view, node.Id)
            .Where(field => field.Id != "plain_text_in" || node.Type != "org.olivevideoeditor.Olive.text3")
            .ToArray();
        var bands = ThreeWayColorIds.Select(id =>
            fields.FirstOrDefault(field => field.Id == id && field.Kind == ParameterKind.Color)).ToArray();
        var wheels = new Dictionary<string, ColorWheelControl>();
        StackPanel? wheelRow = null;
        if (bands.All(field => field != null))
        {
            wheelRow = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
            foreach (var band in bands)
            {
                var field = band!;
                string translated = Labels.ParameterName(node.Type, field.Id, field.Label);
                string caption = field.Element < 0 ? translated : $"{translated} [{field.Element}]";
                var wheel = new ColorWheelControl(ColorValue(field.Value, new(.5, .5, .5, 1)))
                {
                    IsEnabled = !view.Locked
                };
                AutomationProperties.SetName(wheel, caption);
                ToolTip.SetTip(wheel, $"{field.Id} · {field.Kind} · double-click to reset");
                wheels.Add(field.Id, wheel);
                wheelRow.Children.Add(new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        wheel,
                        new TextBlock { Text = caption, HorizontalAlignment = HorizontalAlignment.Center }
                    }
                });
            }
        }

        bool wheelsAdded = false;
        foreach (var field in fields)
        {
            bool isWheel = wheels.TryGetValue(field.Id, out var wheel);
            if (isWheel && !wheelsAdded)
            {
                group.Children.Add(wheelRow!);
                wheelsAdded = true;
            }
            string translated = Labels.ParameterName(node.Type, field.Id, field.Label);
            string label = field.Element < 0 ? translated : $"{translated} [{field.Element}]";
            var box = new TextBox { Text = field.Value, Width = 172, Tag = field.Id, IsEnabled = !view.Locked };
            var check = new CheckBox { IsChecked = field.Value == "1", IsEnabled = !view.Locked };
            var choice = new ComboBox { ItemsSource = field.Options, Width = 172, IsEnabled = !view.Locked };
            if (field.Kind == ParameterKind.Combo && int.TryParse(field.Value, out int index) &&
                index >= 0 && index < field.Options.Count) choice.SelectedIndex = index;

            Slider? slider = null;
            ParameterColorPicker? picker = null;
            Control? typed = null;
            if (field.Kind is ParameterKind.Integer or ParameterKind.Float)
            {
                bool integer = field.Kind == ParameterKind.Integer;
                double value = Number(field.Value, 0);
                double? minimum = field.Minimum is { Count: > 0 } min ? min[0] : null;
                double? maximum = field.Maximum is { Count: > 0 } max ? max[0] : null;
                var range = InspectorNumericMath.Range(value, minimum, maximum, integer);
                slider = new Slider
                {
                    Minimum = range.Minimum, Maximum = range.Maximum,
                    Value = Math.Clamp(value, range.Minimum, range.Maximum),
                    SmallChange = range.Step, LargeChange = range.Step * 10,
                    TickFrequency = range.Step, IsSnapToTickEnabled = integer,
                    Width = 172, IsEnabled = !view.Locked
                };
                typed = slider;
                ToolTip.SetTip(slider, FormattableString.Invariant(
                    $"{field.Id} · {field.Kind} · [{range.Minimum:R}, {range.Maximum:R}]"));
            }
            else if (field.Kind == ParameterKind.Color && !isWheel)
            {
                picker = new ParameterColorPicker(ColorValue(field.Value, new(0, 0, 0, 1)))
                {
                    IsEnabled = !view.Locked
                };
                typed = picker;
            }
            else if (field.Kind == ParameterKind.Boolean) typed = check;
            else if (field.Kind == ParameterKind.Combo && field.Options.Count > 0) typed = choice;

            string Value() => box.Text ?? "";
            string committed = field.Value;
            bool syncing = false, gesturing = false, writing = false;
            void SyncVisual(string text)
            {
                if (field.Kind == ParameterKind.Boolean) check.IsChecked = text == "1";
                if (field.Kind == ParameterKind.Combo && int.TryParse(text, out int selected) &&
                    selected >= 0 && selected < field.Options.Count) choice.SelectedIndex = selected;
                if (slider != null && TryNumber(text, out double number))
                    slider.Value = Math.Clamp(number, slider.Minimum, slider.Maximum);
                if (picker != null && InspectorColorMath.TryParseColor(text, out var picked))
                    picker.Value = InspectorColorMath.Clamp(picked);
                if (wheel != null && InspectorColorMath.TryParseColor(text, out var turned))
                    wheel.Value = InspectorColorMath.Clamp(turned);
            }
            void SetText(string text)
            {
                syncing = true;
                try
                {
                    box.Text = text;
                    SyncVisual(text);
                }
                finally { syncing = false; }
            }
            void Commit()
            {
                string text = Value();
                if (syncing || writing || view.Locked || field.Keys.Count != 0 || text == committed) return;
                writing = true;
                try
                {
                    Try(() => Change(() =>
                    {
                        document.SetParameter(view, node.Id, field, text);
                        committed = text;
                    }));
                }
                finally { writing = false; }
            }
            void BeginGesture()
            {
                if (syncing || gesturing || view.Locked || field.Keys.Count != 0) return;
                Try(() =>
                {
                    EnsureApplied();
                    ClearCache();
                    document.BeginParameterGesture(label);
                    gesturing = true;
                });
            }
            void ValueChanged()
            {
                if (!gesturing) { Commit(); return; }
                Try(() =>
                {
                    try
                    {
                        document.PreviewParameter(view, node.Id, field, Value());
                        sequenceViewer.Redraw();
                    }
                    catch { EndGesture(false); throw; }
                });
            }
            void EndGesture(bool commit)
            {
                if (!gesturing) return;
                gesturing = false;
                Try(() => Finish(commit));
            }
            void Finish(bool commit)
            {
                try { document.EndParameterGesture(commit); }
                catch
                {
                    SetText(committed);
                    if (commit) document.EndParameterGesture(false);
                    throw;
                }
                if (commit)
                {
                    committed = Value();
                    status.Text = Labels.Changed;
                    Refresh();
                }
                else
                {
                    SetText(committed);
                    sequenceViewer.Redraw();
                }
            }
            void SetColor(RgbaColor color)
            {
                if (syncing || view.Locked) return;
                SetText(InspectorColorMath.FormatColor(color));
                ValueChanged();
            }
            box.TextChanged += (_, _) =>
            {
                if (syncing) return;
                syncing = true;
                try { SyncVisual(box.Text ?? ""); }
                finally { syncing = false; }
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                Commit();
                e.Handled = true;
            };
            box.LostFocus += (_, _) => Commit();
            check.IsCheckedChanged += (_, _) =>
            {
                if (syncing || view.Locked) return;
                SetText(check.IsChecked == true ? "1" : "0");
                Commit();
            };
            choice.SelectionChanged += (_, _) =>
            {
                if (syncing || view.Locked || choice.SelectedIndex < 0) return;
                SetText(choice.SelectedIndex.ToString(CultureInfo.InvariantCulture));
                Commit();
            };
            if (slider != null)
            {
                IPointer? pointer = null;
                slider.ValueChanged += (_, _) =>
                {
                    if (syncing || view.Locked) return;
                    SetText(field.Kind == ParameterKind.Integer ?
                        Math.Round(slider.Value).ToString(CultureInfo.InvariantCulture) :
                        slider.Value.ToString("R", CultureInfo.InvariantCulture));
                    ValueChanged();
                };
                slider.AddHandler(PointerPressedEvent, (_, e) =>
                {
                    if (!e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed || gesturing) return;
                    BeginGesture();
                    if (gesturing) pointer = e.Pointer;
                }, RoutingStrategies.Tunnel);
                slider.AddHandler(PointerReleasedEvent, (_, e) =>
                {
                    if (e.Pointer != pointer) return;
                    pointer = null;
                    EndGesture(true);
                }, RoutingStrategies.Tunnel, true);
                slider.AddHandler(PointerCaptureLostEvent, (_, e) =>
                {
                    if (e.Pointer != pointer) return;
                    pointer = null;
                    EndGesture(false);
                }, RoutingStrategies.Bubble, true);
            }
            if (picker != null) picker.ColorCommitted += SetColor;
            if (wheel != null)
            {
                wheel.GestureStarted += BeginGesture;
                wheel.ColorChanged += SetColor;
                wheel.GestureEnded += EndGesture;
            }

            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, $"{field.Id} · {field.Kind}");
            if (typed != null)
            {
                AutomationProperties.SetName(typed, label);
                if (!Equals(ToolTip.GetTip(typed), null)) ToolTip.SetTip(box, ToolTip.GetTip(typed));
            }
            if (picker != null) AutomationProperties.SetName(picker.SwatchButton, $"{label} color picker");
            parameterTargets.TryAdd(node.Id, box);
            var editor = new StackPanel { Spacing = 5 };
            if (typed != null) editor.Children.Add(typed);
            editor.Children.Add(box);
            group.Children.Add(Field(label, editor));
            if (!field.Animatable) continue;
            AddKeys(field.Keys, view.Locked, Labels.MediaTime, key => SetText(key.Value),
                (time, mode) => Change(() => document.SetParameter(view, node.Id, field, Value(), time, mode)),
                time => Change(() => document.RemoveKey(view, node.Id, field, time)), group);
        }
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static double Number(string text, double fallback) => TryNumber(text, out double value) ? value : fallback;

    private static RgbaColor ColorValue(string text, RgbaColor fallback) =>
        InspectorColorMath.TryParseColor(text, out var color) ? InspectorColorMath.Clamp(color) : fallback;

    private void AddKeys(IReadOnlyList<EffectKey> keys, bool locked, string hint, Action<EffectKey> select,
        Action<Rational, CurveMode> set, Action<Rational> remove, StackPanel? container = null)
    {
        container ??= effectStack;
        var time = new TextBox { Text = "0/1", Width = 90, IsEnabled = !locked };
        ToolTip.SetTip(time, hint);
        AutomationProperties.SetName(time, hint);
        var curve = new ComboBox { ItemsSource = Labels.Curves, SelectedIndex = 1, Width = 105, IsEnabled = !locked };
        var write = ActionButton("◆", () =>
        {
            string[] parts = (time.Text ?? "").Split('/');
            if (parts.Length != 2 || !long.TryParse(parts[0], out long n) || n < 0 ||
                !long.TryParse(parts[1], out long d) || d <= 0) throw new FormatException(hint);
            set(new Rational(n, d), (CurveMode)curve.SelectedIndex);
        }, Labels.SetKey);
        write.IsEnabled = !locked;
        container.Children.Add(Row(time, curve, write));
        foreach (var key in keys)
        {
            string at = $"{key.Time.Numerator}/{key.Time.Denominator}";
            var read = ActionButton($"{at}   {key.Value}", () =>
            {
                time.Text = at;
                select(key);
                curve.SelectedIndex = (int)key.Mode;
            });
            var delete = ActionButton("×", () => remove(key.Time), Labels.DeleteKey);
            delete.IsEnabled = !locked;
            container.Children.Add(Row(read, delete));
        }
    }
}
