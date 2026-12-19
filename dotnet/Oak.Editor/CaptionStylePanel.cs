using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Button StyleButton(Sequence sequence, Captions before, int track, Guid? cue)
    {
        var button = ActionButton(Labels.CaptionStyle, () =>
        {
            EnsureApplied();
            if (sequence.Id != selected?.Id) throw new InvalidOperationException(Labels.Select);
            var dialog = CaptionStyleDialog(before.Style(track, cue), cue.HasValue, style =>
            {
                var next = before.SetStyle(track, cue, style);
                Change(() => document.ReplaceCaptions(sequence.Id, before, next));
            });
            _ = dialog.ShowDialog(this);
        });
        bool linked = !cue.HasValue && before.StyleLink(track) != null;
        button.IsEnabled = !before.Tracks[track].Locked && !linked;
        if (linked) ToolTip.SetTip(button, Labels.DetachStyle);
        return button;
    }

    private static Window CaptionStyleDialog(CaptionStyle current, bool local, Action<CaptionStyle?> commit)
    {
        var language = Labels.StyleFields;
        var culture = CultureInfo.InvariantCulture;
        var window = new Window
        {
            Title = Labels.CaptionStyle, Width = 450, Height = 630, MinWidth = 430, MinHeight = 280,
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        var error = new TextBlock { Foreground = Brushes.OrangeRed, TextWrapping = TextWrapping.Wrap };
        TextBox Box(string value, string id) => new() { Text = value, Tag = id, Width = 182 };
        TextBox Number(double value, string id) => Box(value.ToString("R", culture), id);
        double Read(TextBox value) => double.Parse(value.Text ?? "", NumberStyles.Float, culture);
        var font = Box(current.Font, "font");
        var size = Number(current.Size, "size");
        var weight = Box(current.Weight.ToString(culture), "weight");
        var italic = new CheckBox { Content = language[3], IsChecked = current.Italic };
        var underline = new CheckBox { Content = language[4], IsChecked = current.Underline };
        var color = Box(current.Color, "rgba");
        var background = Box(current.Background, "background");
        var stroke = Number(current.Stroke, "stroke");
        var strokeColor = Box(current.StrokeColor, "stroke_color");
        var glow = Number(current.Glow, "glow");
        var bypass = new CheckBox { Content = Labels.Bypass, IsChecked = current.Bypass };
        var motion = new ComboBox { ItemsSource = Labels.Motions, SelectedIndex = (int)current.Motion, Width = 182 };
        var unit = new ComboBox { ItemsSource = Labels.Units, SelectedIndex = (int)current.Unit, Width = 182 };
        var duration = Box(current.Duration.ToString(culture), "duration");
        var reverse = new CheckBox { Content = language[13], IsChecked = current.Reverse };
        Button Submit(string title, Func<CaptionStyle?> read)
        {
            var button = new Button { Content = title };
            button.Click += (_, _) =>
            {
                try { commit(read()); window.Close(); }
                catch (Exception e) { error.Text = e.Message; }
            };
            return button;
        }
        var apply = Submit(Labels.Apply, () => current with
        {
            Font = font.Text ?? "", Size = Read(size), Weight = int.Parse(weight.Text ?? "", culture),
            Italic = italic.IsChecked == true, Underline = underline.IsChecked == true,
            Color = color.Text ?? "", Background = background.Text ?? "", Stroke = Read(stroke),
            StrokeColor = strokeColor.Text ?? "", Glow = Read(glow), Bypass = bypass.IsChecked == true,
            Motion = (CaptionMotion)motion.SelectedIndex, Unit = (CaptionUnit)unit.SelectedIndex,
            Duration = long.Parse(duration.Text ?? "", culture), Reverse = reverse.IsChecked == true
        });
        var cancel = new Button { Content = Labels.Discard };
        cancel.Click += (_, _) => window.Close();
        var actions = Row(apply, cancel);
        if (local) actions.Children.Add(Submit(Labels.Inherit, () => null));
        window.Content = new ScrollViewer
        {
            Content = new StackPanel
            {
                Spacing = 10, Margin = new Thickness(16),
                Children =
                {
                    Row(Field(language[0], font), Field(language[1], size)),
                    Row(Field(language[2], weight), italic, underline),
                    Row(Field(language[5], color), Field(language[6], background)),
                    Row(Field(language[7], stroke), Field(language[8], strokeColor)),
                    Row(Field(language[9], glow), bypass),
                    Row(Field(language[10], motion), Field(language[11], unit)),
                    Row(Field(language[12], duration), reverse), error, actions
                }
            }
        };
        return window;
    }
}
