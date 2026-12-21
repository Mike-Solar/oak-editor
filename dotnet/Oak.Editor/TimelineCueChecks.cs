using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.Interactivity;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    // Exercise actual pointer routing and the document undo boundary, not just
    // the immutable caption operation. The two test tracks overlap in time.
    private void VerifyCueTimeline(ulong sequence, CaptionCue original)
    {
        using var mouse = new Pointer(73, PointerType.Mouse, true);
        var lanes = timeline.DropSurface;
        var before = document.ReadCaptions(sequence);
        long position = EditHistory.Position;
        long head = sequenceViewer.Position;
        Button Find(string text)
        {
            UpdateLayout();
            return lanes.Children.OfType<Button>().Single(b => b.Content is TextBlock t && t.Text == text);
        }
        void UndoEdit()
        {
            if (EditHistory.Position != position + 1) throw new Exception($"Expected one subtitle edit: {status.Text}");
            undo.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            var tracks = document.ReadCaptions(sequence).Tracks;
            for (int i = 0; i < tracks.Count; i++)
                if (!tracks[i].Cues.SequenceEqual(before.Tracks[i].Cues)) throw new Exception("Subtitle undo lost fragments");
        }
        void Gesture(bool? headEdge, int frames, bool transfer = false, int clicks = 1)
        {
            var button = Find(original.Text);
            double x = headEdge switch { true => 2, false => button.Width - 2, _ => button.Width / 2 };
            double dy = transfer ? Canvas.GetTop(Find(before.Tracks[1].Cues.Single().Text)) - Canvas.GetTop(button) : 0;
            double unit = (button.Width + 1) / (original.End - original.Start);
            var start = button.TranslatePoint(new Point(x, 15), this)!.Value;
            var end = start + new Vector(unit * frames, dy);
            button.RaiseEvent(new PointerPressedEventArgs(button, mouse, this, start, 0,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, clicks));
            if (clicks == 2) return;
            if (mouse.Captured != lanes || timeline.SelectedCue != original.Id || timeline.SelectedClipCount != 0)
                throw new Exception("Cue pointer capture or selection");
            lanes.RaiseEvent(new PointerEventArgs(PointerMovedEvent, lanes, mouse, this, end, 1,
                new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
            if (timeline.PreviewCount != (frames == 0 ? 0 : 1) || EditHistory.Position != position)
                throw new Exception("Cue preview changed the project");
            lanes.RaiseEvent(new PointerReleasedEventArgs(lanes, mouse, this, end, 2,
                new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
            if (timeline.PreviewCount != 0 || sequenceViewer.Position != head) throw new Exception("Cue gesture moved playhead");
        }

        Gesture(null, 0);
        if (originalCue != null || EditHistory.Position != position) throw new Exception("Single click opened cue editor");
        SendKey(timeline, Key.C);
        captionTrack.SelectedIndex = 1;
        UpdateLayout();
        if (captionRows.Children.Count(t => t.IsVisible) != 1 || !captionRows.Children[1].IsVisible)
            throw new Exception("Track dropdown did not select exactly one track");
        sequenceViewer.Seek(head + 1);
        SendKey(timeline, Key.V, KeyModifiers.Control | KeyModifiers.Alt);
        if (!document.ReadCaptions(sequence).Tracks[1].Cues.Any(c => c.Text == original.Text && c.Start == original.Start))
            throw new Exception("Caption paste at original time");
        UndoEdit();
        sequenceViewer.Seek(head);
        timeline.Focus();
        SendKey(timeline, Key.V);
        var copied = document.ReadCaptions(sequence);
        var copy = copied.Tracks[1].Cues.Single(c => c.Text == original.Text);
        if (copy.Id == original.Id || copy.Start != head || copy.End - copy.Start != original.End - original.Start ||
            copied.Tracks[0].Cues.Single() != original) throw new Exception("Caption clipboard changed source or timing");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.X);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Count != 0) throw new Exception("Cut did not lift cue");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.Enter, KeyModifiers.None);
        UpdateLayout();
        if (originalCue?.Id != original.Id || captionInput.IsVisible || captionSubmit != captionUpdateButton)
            throw new Exception("Caption edit shortcut or mode");
        captionTrack.SelectedIndex = 1;
        cueText.Text = "Updated";
        SendKey(cueText, Key.Enter);
        var revised = document.ReadCaptions(sequence);
        if (revised.Tracks[0].Cues.Count != 0 || !revised.Tracks[1].Cues.Any(c => c.Id == original.Id && c.Text == "Updated"))
            throw new Exception($"Update and move failed: {status.Text}");
        UndoEdit();
        sequenceViewer.Seek(head);
        Gesture(true, 4);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Single() != (original with { Start = original.Start + 4 }))
            throw new Exception("Subtitle trim start");
        UndoEdit();
        Gesture(false, -4);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Single() != (original with { End = original.End - 4 }))
            throw new Exception("Subtitle trim end");
        UndoEdit();
        Gesture(null, 4, transfer: true);
        var moved = document.ReadCaptions(sequence);
        if (moved.Tracks[0].Cues.Count != 0 || moved.Tracks[1].Cues.Count != 3 ||
            moved.Tracks[1].Cues[1] != (original with { Start = original.Start + 4, End = original.End + 4 }))
            throw new Exception($"Subtitle overwrite transfer: {status.Text}");
        UndoEdit();
        Gesture(null, 0);
        SendKey(timeline, Key.Delete, KeyModifiers.None);
        if (document.ReadCaptions(sequence).Tracks[0].Cues.Count != 0) throw new Exception("Delete selected subtitle");
        UndoEdit();
        Gesture(null, 0, clicks: 2);
        if (originalCue?.Id != original.Id) throw new Exception("Double click did not open cue editor");
        Console.WriteLine("TIMELINE_CUE_EDIT_OK");
    }
}
