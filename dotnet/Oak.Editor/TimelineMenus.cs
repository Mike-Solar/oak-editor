using Avalonia;
using Avalonia.Controls;
using Quercus;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string RemoveTrackLabel => Local("删除轨道", "Delete track");

    private void ConfigureTimelineMenus()
    {
        MenuItem Video() => Item(Labels.NewVideo, () => AddTrack(TrackMedia.Video));
        MenuItem Audio() => Item(Labels.NewAudio, () => AddTrack(TrackMedia.Audio));
        MenuItem Caption() => Item(Labels.AddCaptionTrack, AddCaptionTrack);
        timeline.TrackMenu = track => new ContextMenu { Items = {
            Video(), Audio(), Caption(), new Separator(),
            Item(RemoveTrackLabel, () => AskRemoveTrack(track.Id)) } };
        timeline.DropSurface.ContextMenu = new ContextMenu { Items = {
            Video(), Audio(), Caption(), Item(Labels.AddTextClip, () => TextDialog(null, "")),
            Item(Local("粘贴", "Paste"), () => PasteSelection(false), "Ctrl+V") } };
        timeline.ClipMenu = () => new ContextMenu { Items = {
            Item(Labels.Inspector, () => right.Select(0)), Item(Labels.Nodes, () => center.Select(1)),
            Item(Local("重命名", "Rename"), RenameClip, "F2"),
            Item(Local("速度", "Speed"), EditSpeed, "Ctrl+R"),
            Item(Local("剪切", "Cut"), () => CopySelection(true), "Ctrl+X"),
            Item(Local("复制", "Copy"), () => CopySelection(false), "Ctrl+C"),
            Item(Labels.ToggleEnabled, () => EditSelection(ClipAction.ToggleEnabled)),
            Item(Labels.ToggleLinks, () => EditSelection(ClipAction.ToggleLinks)),
            Item(Labels.DeleteClips, () => timeline.DeleteSelection()),
            Item(Local("波纹删除", "Ripple delete"), () => timeline.DeleteSelection(true), "Shift+Delete")
        } };
    }

    private void AskRemoveTrack(ulong id)
    {
        var seq = ActiveSequence;
        var track = document.Tracks(seq.Id).Single(t => t.Id == id);
        var caption = track.Media == TrackMedia.Subtitle ? document.ReadCaptions(seq.Id).Tracks[track.Index] : null;
        if (track.Locked || caption?.Locked == true)
            throw new InvalidOperationException(Local("请先解锁轨道", "Unlock the track first"));
        int count = caption?.Cues.Count ?? track.Blocks.Count;
        void Remove() => Change(() => document.RemoveTrack(seq.Id, id));
        if (count == 0) { Remove(); return; }
        string name = (track.Media == TrackMedia.Video ? "V" : track.Media == TrackMedia.Audio ? "A" : "S") + (track.Index + 1);
        var yes = new Button { Content = RemoveTrackLabel };
        var no = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var prompt = new TextBlock { Text = Local($"删除 {name} 和其中的 {count} 个片段？", $"Delete {name} and its {count} clips?") };
        var dialog = new Window { Title = RemoveTrackLabel, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new StackPanel
            { Margin = new Thickness(16), Spacing = 14, Children = { prompt, Row(no, yes) } } };
        yes.Click += (_, _) => { dialog.Close(); Try(Remove); };
        no.Click += (_, _) => dialog.Close();
        _ = dialog.ShowDialog(this);
    }

    private void WorkAreaFromSelection()
    {
        var seq = ActiveSequence;
        var ids = timeline.Selection().ToHashSet();
        var blocks = document.Tracks(seq.Id).SelectMany(t => t.Blocks).Where(b => ids.Contains(b.Id)).ToArray();
        long first = blocks.Length == 0 ? sequenceViewer.Position : blocks.Min(b => FrameTime.Count(b.Start, seq.FrameRate));
        long end = blocks.Length == 0 ? checked(first + 1) : blocks.Max(b => FrameTime.Count(b.End, seq.FrameRate));
        Change(() => document.WorkArea(seq.Id, SequenceTime(seq, first), SequenceTime(seq, end), true));
    }
}
