using Avalonia.Controls;
using Avalonia.Media;
using Quercus;

internal sealed partial class Workspace
{
    private Panels right = null!;
    private Button addCaptionTrack = null!;
    private readonly StackPanel captionRows = new() { Spacing = 12 };
    private readonly TextBox captionText = new() { AcceptsReturn = true, MinHeight = 72, TextWrapping = TextWrapping.Wrap };
    private readonly TextBox captionStart = new() { Text = "0", Width = 110 };
    private readonly TextBox captionLength = new() { Text = "60", Width = 110 };

    private Control BuildCaptions()
    {
        addCaptionTrack = ActionButton(Labels.AddCaptionTrack, AddCaptionTrack);
        return ListPanel(new StackPanel
        {
            Spacing = 10,
            Children =
            {
                Field(Labels.Captions, captionText),
                Row(Field(Labels.StartFrame, captionStart), Field(Labels.FrameCount, captionLength)),
                ActionButton(Labels.UsePlayhead, () => captionStart.Text = sequenceViewer.Position.ToString()),
                captionRows
            }
        });
    }

    private void AddCaptionTrack()
    {
        if (selected is not { } seq) return;
        var before = document.ReadCaptions(seq.Id);
        int number = before.Tracks.Count + 1;
        var after = before.AddTrack($"{Labels.Captions} {number}", anchor: number == 2 ? 1 : 7);
        Change(() => document.ReplaceCaptions(seq.Id, before, after));
        right.Select(2);
    }

    private void FillCaptions(Sequence? sequence, Captions? captions)
    {
        addCaptionTrack.IsEnabled = sequence.HasValue;
        captionRows.Children.Clear();
        if (sequence is not { } seq || captions == null) return;
        for (int i = 0; i < captions.Tracks.Count; i++)
        {
            int index = i;
            var track = captions.Tracks[i];
            void Commit(Captions next)
            {
                if (selected?.Id != seq.Id) throw new InvalidOperationException(Labels.Select);
                Change(() => document.ReplaceCaptions(seq.Id, captions, next));
            }
            var visible = ActionButton(track.Visible ? Labels.Hide : Labels.Show,
                () => Commit(captions.Configure(index, !track.Visible, track.Locked, track.Anchor)));
            var toggleLock = ActionButton(track.Locked ? Labels.Unlock : Labels.Lock,
                () => Commit(captions.Configure(index, track.Visible, !track.Locked, track.Anchor)));
            var anchor = new ComboBox { ItemsSource = Labels.Anchors, SelectedIndex = track.Anchor, IsEnabled = !track.Locked };
            Avalonia.Automation.AutomationProperties.SetName(anchor, Labels.Anchor);
            var move = ActionButton(Labels.ApplyPosition, () =>
                Commit(captions.Configure(index, track.Visible, track.Locked, anchor.SelectedIndex)));
            var insert = ActionButton(Labels.InsertCaption, () =>
            {
                if (!long.TryParse(captionStart.Text, out long start) || start < 0 ||
                    !long.TryParse(captionLength.Text, out long length) || length <= 0 ||
                    start > int.MaxValue - length ||
                    (Int128)(start + length) * seq.FrameRate.Denominator * 48000 > (Int128)long.MaxValue * seq.FrameRate.Numerator ||
                    string.IsNullOrWhiteSpace(captionText.Text) || captionText.Text.Contains('\0'))
                    throw new ArgumentException(Labels.InvalidCaption);
                Commit(captions.Insert(index, start, start + length, captionText.Text));
                sequenceViewer.Seek(start);
                captionStart.Text = (start + length).ToString();
                captionText.Clear();
            });
            insert.IsEnabled = move.IsEnabled = !track.Locked;
            captionRows.Children.Add(new StackPanel
            {
                Spacing = 5,
                Children =
                {
                    new TextBlock { Text = $"S{i + 1}   {track.Name}   ·   {track.Language}", FontWeight = FontWeight.Bold },
                    Row(visible, toggleLock, insert), Row(anchor, move)
                }
            });
        }
    }
}
