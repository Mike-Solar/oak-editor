using Avalonia.Controls;
using Avalonia.Input;
using Quercus;

internal sealed partial class Workspace
{
    // A snapshot keeps cut cues alive even after their source track is removed.
    // Clipboard times are in sequence frames, just like the A/V clipboard.
    private sealed record CaptionCopy(Captions Snapshot, (int Track, CaptionCue Cue)[] Items,
        Rational Rate, long? MediaStart);
    private CaptionCopy? captionClipboard;

    private void CopyWithCaptions(bool cut)
    {
        var seq = ActiveSequence;
        var snapshot = document.ReadCaptions(seq.Id);
        var cues = timeline.SelectedCues;
        var items = snapshot.Tracks.SelectMany((track, i) => track.Cues.Where(c => cues.Contains(c.Id))
            .Select(c => (i, c))).ToArray();
        if (items.Length != cues.Count) throw new InvalidOperationException(Labels.Select);
        var ids = timeline.Selection();
        long? start = null;
        if (ids.Length != 0)
        {
            start = document.PlanMove(seq.Id, ids).Moving.Min(span => span.Start);
            document.CopyTimeline(seq.Id, ids);
        }
        captionClipboard = new(snapshot, items, seq.FrameRate, start);
        if (cut) Change(() => document.DeleteSelection(seq.Id, ids, cues.ToArray(), false));
    }

    private void PasteCaption(bool originalTime = false, bool insert = false)
    {
        if (captionClipboard is not { } clip) return;
        var seq = ActiveSequence;
        if (!seq.FrameRate.Equals(clip.Rate))
            throw new InvalidOperationException(Local("字幕帧率与序列不符", "Caption frame rate differs from sequence"));
        var before = document.ReadCaptions(seq.Id);
        var placements = new List<(Guid, int, long)>();
        long first = clip.Items.Min(item => item.Cue.Start);
        if (clip.MediaStart is long media) first = Math.Min(first, media);
        long shift = originalTime ? 0 : sequenceViewer.Position - first;
        // Single-track copies target the dropdown. Multi-track copies retain
        // their lane numbers, including gaps between subtitle tracks.
        bool retarget = clip.MediaStart == null && clip.Items.All(item => item.Track == clip.Items[0].Track);
        foreach (var (track, cue) in clip.Items)
        {
            int index = retarget ? captionTrack.SelectedIndex : track;
            if ((uint)index >= before.Tracks.Count || retarget && before.Tracks[index].Id != captionTrackId)
                throw new InvalidOperationException(Labels.AddCaptionTrack);
            placements.Add((cue.Id, index, checked(cue.Start + shift)));
        }
        var after = before.PasteCues(clip.Snapshot, placements);
        if (clip.MediaStart is long origin)
            Change(() => document.PasteWithCaptions(seq.Id, checked(origin + shift), insert, before, after));
        else Change(() => document.ReplaceCaptions(seq.Id, before, after));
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
        Item(Local("剪切", "Cut"), () => CopySelection(true), "Ctrl+X"),
        Item(Local("复制", "Copy"), () => CopySelection(false), "Ctrl+C"),
        Item(Local("粘贴", "Paste"), () => PasteSelection(false), "Ctrl+V"),
        SelectEarlier(), SelectLater(),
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
