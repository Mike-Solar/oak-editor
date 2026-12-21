using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class Workspace
{
    // A snapshot keeps cut cues alive even after their source track is removed.
    // Clipboard times are in sequence frames, just like the A/V clipboard.
    private (Captions Snapshot, Guid Id, Rational Rate)? captionClipboard;

    private void CopyCaption(Guid id, bool cut)
    {
        var seq = ActiveSequence;
        var snapshot = document.ReadCaptions(seq.Id);
        int track = Enumerable.Range(0, snapshot.Tracks.Count).Single(i => snapshot.Tracks[i].Cues.Any(c => c.Id == id));
        if (cut) Change(() => document.ReplaceCaptions(seq.Id, snapshot, snapshot.Remove(track, id)));
        captionClipboard = (snapshot, id, seq.FrameRate);
    }

    private void PasteCaption(bool originalTime = false)
    {
        if (captionClipboard is not { } clip) return;
        var seq = ActiveSequence;
        if (!seq.FrameRate.Equals(clip.Rate))
            throw new InvalidOperationException(Local("字幕帧率与序列不符", "Caption frame rate differs from sequence"));
        var before = document.ReadCaptions(seq.Id);
        int index = captionTrack.SelectedIndex;
        if (index < 0 || index >= before.Tracks.Count || before.Tracks[index].Id != captionTrackId)
            throw new InvalidOperationException(Labels.AddCaptionTrack);
        long start = originalTime ? clip.Snapshot.Tracks.SelectMany(t => t.Cues).Single(c => c.Id == clip.Id).Start
            : sequenceViewer.Position;
        var after = before.PasteCue(clip.Snapshot, clip.Id, index, start);
        Change(() => document.ReplaceCaptions(seq.Id, before, after));
    }

    private void JumpCaption(bool next)
    {
        var cues = document.ReadCaptions(ActiveSequence.Id).Tracks.ElementAtOrDefault(captionTrack.SelectedIndex)?.Cues;
        long frame = sequenceViewer.Position;
        var cue = next ? cues?.FirstOrDefault(c => c.Start > frame) : cues?.LastOrDefault(c => c.Start < frame);
        if (cue != null) sequenceViewer.Seek(cue.Start);
    }

    private ContextMenu CueMenu(Guid id) => new() { Items =
    {
        Item(Local("编辑字幕", "Edit caption"), () => OpenCaption(id), "Enter"),
        Item(Local("剪切", "Cut"), () => CopyCaption(id, true), "Ctrl+X"),
        Item(Local("复制", "Copy"), () => CopyCaption(id, false), "Ctrl+C"),
        Item(Local("粘贴", "Paste"), () => PasteCaption(), "Ctrl+V"),
        Item(Labels.DeleteCaption, () => timeline.DeleteSelection(false), "Delete")
    } };

    private bool CaptionKey(KeyEventArgs e)
    {
        const KeyModifiers ctrl = KeyModifiers.Control;
        bool inForm = captionInput.IsKeyboardFocusWithin || captionTiming.IsKeyboardFocusWithin ||
            cueEditor.IsKeyboardFocusWithin || captionTrack.IsKeyboardFocusWithin;
        if (inForm && e.Key == Key.Enter && e.KeyModifiers == ctrl)
        {
            Try(SubmitCaptionForm);
            return true;
        }
        if (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox) return false;
        switch (e.KeyModifiers, e.Key)
        {
            case (ctrl | KeyModifiers.Shift, Key.C): Try(StartCaption); break;
            case (ctrl | KeyModifiers.Alt, Key.C): Try(AddCaptionTrack); break;
            case (KeyModifiers.Alt, Key.Up or Key.Down): Try(() => JumpCaption(e.Key == Key.Down)); break;
            case (KeyModifiers.None, Key.Enter) when timeline.IsKeyboardFocusWithin && timeline.SelectedCue is { } id:
                Try(() => OpenCaption(id)); break;
            case (ctrl | KeyModifiers.Alt, Key.V) when captionClipboard != null: Try(() => PasteCaption(true)); break;
            case (ctrl, Key.V) when captionClipboard != null && inForm: Try(() => PasteCaption()); break;
            default: return false;
        }
        return true;
    }
}
