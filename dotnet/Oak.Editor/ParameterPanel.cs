using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Automation;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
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
                ToolTip.SetTip(wheel, $"{caption} · {Labels.Translate("avalonia.DoubleClickToReset",
                    Labels.Chinese ? "双击重置" : "Double-click to reset")}");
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
            bool numeric = field.Kind is ParameterKind.Integer or ParameterKind.Float;
            var box = new TextBox
            {
                Text = numeric ? PassiveNumber(field.Value) : field.Value,
                Width = numeric ? 88 : 172, Tag = field.Id, IsEnabled = !view.Locked
            };
            var check = new CheckBox { IsChecked = field.Value == "1", IsEnabled = !view.Locked };
            var choice = new ComboBox { ItemsSource = field.Options, Width = 172, IsEnabled = !view.Locked };
            if (field.Kind == ParameterKind.Combo && int.TryParse(field.Value, out int index) &&
                index >= 0 && index < field.Options.Count) choice.SelectedIndex = index;

            Slider? slider = null;
            ParameterColorPicker? picker = null;
            Control? typed = null;
            string hint = label;
            if (numeric)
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
                    HorizontalAlignment = HorizontalAlignment.Stretch,
                    VerticalAlignment = VerticalAlignment.Center, MinHeight = 32,
                    IsEnabled = !view.Locked
                };
                box.MinHeight = 32;
                box.VerticalAlignment = VerticalAlignment.Center;
                typed = slider;
                hint = $"{label} [{CompactNumber(range.Minimum)}, {CompactNumber(range.Maximum)}]";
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

            string current = field.Value;
            string Value() => current;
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
                    picker.Value = picked;
                if (wheel != null && InspectorColorMath.TryParseColor(text, out var turned))
                    wheel.Value = InspectorColorMath.Clamp(turned);
            }
            void SetText(string text)
            {
                current = text;
                syncing = true;
                try
                {
                    box.Text = numeric && !box.IsFocused ? PassiveNumber(text) : text;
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
            // Capture the exact edit synchronously. A deferred TextChanged would also
            // fire after formatting and replace the stored value with the rounded label.
            box.TextChanging += (_, _) =>
            {
                if (syncing) return;
                current = box.Text ?? "";
                syncing = true;
                try { SyncVisual(current); }
                finally { syncing = false; }
            };
            box.GotFocus += (_, _) =>
            {
                if (!numeric || syncing) return;
                syncing = true;
                try { box.Text = current; }
                finally { syncing = false; }
            };
            box.KeyDown += (_, e) =>
            {
                if (e.Key != Key.Enter) return;
                Commit();
                e.Handled = true;
            };
            box.LostFocus += (_, _) =>
            {
                Commit();
                if (numeric) SetText(current);
            };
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
            if (picker != null)
            {
                picker.ColorCommitted += SetColor;
                picker.EyedropperEnabled = !view.Locked && field.Keys.Count == 0;
                picker.EyedropperRequested += () => Try(() =>
                {
                    // Preview only the swatch. Re-rendering the effect while sampling
                    // would change the pixel under the pointer and pollute undo.
                    var before = picker.Value;
                    BeginEyedropper(() => picker.IsEffectivelyEnabled,
                        sampled => picker.Value = sampled,
                        commit =>
                        {
                            if (commit && picker.IsEffectivelyEnabled) SetColor(picker.Value);
                            else picker.Value = before;
                        });
                });
            }
            if (wheel != null)
            {
                wheel.GestureStarted += BeginGesture;
                wheel.ColorChanged += SetColor;
                wheel.GestureEnded += EndGesture;
            }

            AutomationProperties.SetName(box, label);
            ToolTip.SetTip(box, hint);
            if (typed != null) AutomationProperties.SetName(typed, label);
            if (picker != null) AutomationProperties.SetName(picker.SwatchButton, $"{label} color picker");
            parameterTargets.TryAdd(node.Id, box);
            if (slider != null)
            {
                var numericRow = new Grid { ColumnDefinitions = new("*,Auto"), MinHeight = 32 };
                slider.Margin = new Thickness(0, 0, 8, 0);
                Grid.SetColumn(box, 1);
                numericRow.Children.Add(slider);
                numericRow.Children.Add(box);
                group.Children.Add(new StackPanel
                {
                    Spacing = 4,
                    Children =
                    {
                        new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap },
                        numericRow
                    }
                });
            }
            else
            {
                var editor = new StackPanel { Spacing = 5 };
                if (typed != null) editor.Children.Add(typed);
                editor.Children.Add(box);
                group.Children.Add(Field(label, editor));
            }
            if (!field.Animatable) continue;
            AddKeys(field.Keys, view.Locked, Labels.MediaTime, key => SetText(key.Value),
                (time, mode) => Change(() => document.SetParameter(view, node.Id, field, Value(), time, mode)),
                time => Change(() => document.RemoveKey(view, node.Id, field, time)), group, collapseEmpty: true);
        }
    }

    private static bool TryNumber(string text, out double value) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);

    private static string CompactNumber(double value) => value.ToString("G6", CultureInfo.InvariantCulture);

    private static string PassiveNumber(string text) =>
        TryNumber(text, out double value) ? CompactNumber(value) : text;

    private static double Number(string text, double fallback) => TryNumber(text, out double value) ? value : fallback;

    private static RgbaColor ColorValue(string text, RgbaColor fallback) =>
        InspectorColorMath.TryParseColor(text, out var color) ? InspectorColorMath.Clamp(color) : fallback;

    private void AddKeys(IReadOnlyList<EffectKey> keys, bool locked, string hint, Action<EffectKey> select,
        Action<Rational, CurveMode> set, Action<Rational> remove, StackPanel? container = null,
        bool collapseEmpty = false)
    {
        container ??= effectStack;
        string timeLabel = hint == Labels.SequenceTime ?
            Labels.Translate("avalonia.KeySequenceSeconds", Labels.Chinese ? "序列时间（秒）" : "Sequence time (seconds)") :
            Labels.Translate("avalonia.KeyMediaSeconds", Labels.Chinese ? "素材时间（秒）" : "Media time (seconds)");
        string interpolationLabel = Labels.Translate("avalonia.KeyInterpolation", Labels.Chinese ? "插值方式" : "Interpolation");
        string timeHint = Labels.Translate("avalonia.KeyTimeHint", Labels.Chinese ? "秒，例如 0.5 或 1/2" : "Seconds, e.g. 0.5 or 1/2");
        var timeCaption = new TextBlock { Text = timeLabel, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var curveCaption = new TextBlock { Text = interpolationLabel, TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var time = new TextBox
        {
            Text = "0", MinWidth = 0, HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !locked
        };
        ToolTip.SetTip(time, $"{timeLabel} · {timeHint}");
        AutomationProperties.SetName(time, timeLabel);
        var curve = new ComboBox
        {
            ItemsSource = Labels.Curves, SelectedIndex = 1, MinWidth = 0,
            HorizontalAlignment = HorizontalAlignment.Stretch, IsEnabled = !locked
        };
        ToolTip.SetTip(curve, interpolationLabel);
        AutomationProperties.SetName(curve, interpolationLabel);
        var write = ActionButton("◆", () =>
        {
            set(Oak.Application.KeyTime.Parse(time.Text), (CurveMode)curve.SelectedIndex);
        }, Labels.SetKey);
        write.IsEnabled = !locked;
        var editor = new Grid
        {
            ColumnDefinitions = new("*,*,Auto"), RowDefinitions = new("Auto,Auto"),
            ColumnSpacing = 6, RowSpacing = 4
        };
        void Place(Control control, int row, int column)
        {
            Grid.SetRow(control, row);
            Grid.SetColumn(control, column);
            editor.Children.Add(control);
        }
        Place(timeCaption, 0, 0);
        Place(curveCaption, 0, 1);
        Place(time, 1, 0);
        Place(curve, 1, 1);
        Place(write, 1, 2);
        if (collapseEmpty && keys.Count == 0)
        {
            var reveal = new Avalonia.Controls.Primitives.ToggleButton
            {
                Content = "◇", HorizontalAlignment = HorizontalAlignment.Left, MinWidth = 32, MinHeight = 32, Padding = new Thickness(6, 2),
                HorizontalContentAlignment = HorizontalAlignment.Center,
                VerticalContentAlignment = VerticalAlignment.Center
            };
            var caption = Labels.Translate("avalonia.Keyframes", Local("关键帧", "Keyframes"));
            AutomationProperties.SetName(reveal, caption);
            ToolTip.SetTip(reveal, caption);
            void ShowEditor(bool show)
            {
                reveal.Content = (show ? "▾ " : "▸ ") + caption;
                editor.IsVisible = show;
            }
            reveal.IsCheckedChanged += (_, _) => ShowEditor(reveal.IsChecked == true);
            ShowEditor(false);
            container.Children.Add(reveal);
        }
        container.Children.Add(editor);
        foreach (var key in keys)
        {
            string at = KeyTime.Format(key.Time);
            var read = ActionButton($"{at}   {key.Value}", () =>
            {
                time.Text = at;
                select(key);
                curve.SelectedIndex = (int)key.Mode;
            });
            read.MinWidth = 0;
            read.HorizontalAlignment = HorizontalAlignment.Stretch;
            read.HorizontalContentAlignment = HorizontalAlignment.Left;
            AutomationProperties.SetName(read, $"{timeLabel} {at}, {key.Value}");
            ToolTip.SetTip(read, $"{at}   {key.Value}");
            var delete = ActionButton("×", () => remove(key.Time), Labels.DeleteKey);
            delete.IsEnabled = !locked;
            var row = new Grid { ColumnDefinitions = new("*,Auto"), ColumnSpacing = 6 };
            Grid.SetColumn(delete, 1);
            row.Children.Add(read);
            row.Children.Add(delete);
            container.Children.Add(row);
        }
    }
}
