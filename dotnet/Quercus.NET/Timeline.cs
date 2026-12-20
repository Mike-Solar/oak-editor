namespace Quercus;

public enum TrackMedia { Video, Audio, Subtitle }
public enum ClipAction { ToggleEnabled, ToggleLinks }
public enum TrackSwitch { Locked, Muted, Solo }
public sealed record TimelineBlock(ulong Id, string Name, Rational Start, Rational End, bool IsClip)
{
    public ulong? FootageId { get; init; }
    public Rational MediaIn { get; init; }
    public bool Enabled { get; init; }
    public VideoSource? Video { get; init; }
    public AudioSource? Audio { get; init; }
    internal bool Spans(Rational point) => IsClip &&
        (Int128)Start.Numerator * point.Denominator < (Int128)point.Numerator * Start.Denominator &&
        (Int128)End.Numerator * point.Denominator > (Int128)point.Numerator * End.Denominator;
}
public sealed record TimelineTrack(ulong Id, TrackMedia Media, int Index, IReadOnlyList<TimelineBlock> Blocks,
    bool Locked, bool Muted, bool Solo);

public sealed unsafe partial class EditorSession
{
    public string ProjectName
    {
        get
        {
            CheckAccess();
            return GraphText((p, n) => Native.project_name(project, p, n));
        }
    }

    /// <summary>Snapshot the live tracks in list order, leaving gaps as empty time.</summary>
    public IReadOnlyList<TimelineTrack> Tracks(ulong sequence)
    {
        CheckAccess();
        var tracks = new List<TimelineTrack>();
        int lists = Native.sequence_track_list_count(project, sequence);
        for (int i = 0; i < lists; i++)
        {
            ulong list = Native.sequence_track_list_at(project, sequence, i);
            int kind = Native.tracklist_kind(project, list);
            if (kind is < 0 or > 2) throw new InvalidDataException("Unknown track list");
            int count = Native.tracklist_track_count(project, list);
            for (int j = 0; j < count; j++)
            {
                ulong track = Native.tracklist_track_at(project, list, j);
                var blocks = new List<TimelineBlock>();
                int size = Native.track_block_count(project, track);
                for (int k = 0; k < size; k++)
                {
                    ulong block = Native.track_block_at(project, track, k);
                    int type = Native.node_kind(project, block);
                    if (type == 6) continue; // Gap
                    string name = NodeLabel(block);
                    ulong footage = Native.block_footage(project, block);
                    var start = Native.block_in(project, block);
                    var end = Native.block_out(project, block);
                    VideoSource? video = null;
                    StreamVideoParams shape = default;
                    bool picture = kind == (int)TrackMedia.Video && type == 5 &&
                        Native.footage_video_params(project, footage, 0, &shape) != 0 &&
                        shape.width > 0 && shape.height > 0 && Native.block_reversed(project, block) == 0 &&
                        Native.block_speed(project, block) > 0;
                    AudioSource? audio = null;
                    bool sound = kind == (int)TrackMedia.Audio && type == 5 &&
                        Native.footage_audio_stream_count(project, footage) > 0;
                    if ((picture || sound || name.Length == 0) && Native.footage_filename(project, footage, null, 0) > 0)
                    {
                        string path = FootagePath(footage);
                        if (name.Length == 0) name = Path.GetFileName(path);
                        if (picture) video = new(footage, path, Native.block_media_in(project, block), shape.width, shape.height);
                        if (sound)
                        {
                            static double Seconds(Rational t) => (double)t.Numerator / t.Denominator;
                            audio = new(path, Seconds(Native.block_media_in(project, block)), Seconds(end) - Seconds(start),
                                Native.block_speed(project, block), Native.block_reversed(project, block) != 0);
                        }
                    }
                    blocks.Add(new(block, name, start, end, type == 5) {
                        Audio = audio, Video = video,
                        MediaIn = Native.block_media_in(project, block),
                        Enabled = Native.block_enabled(project, block) != 0,
                        FootageId = Native.node_id_is_valid(footage) != 0 ? footage : null
                    });
                }
                tracks.Add(new(track, (TrackMedia)kind, j, blocks, Native.track_locked(project, track) != 0,
                    Native.track_muted(project, track) != 0, Native.track_solo(project, track) != 0));
            }
        }
        return tracks;
    }

    public ulong AddTrack(TrackMedia media)
    {
        if (media is not (TrackMedia.Video or TrackMedia.Audio))
            throw new ArgumentException("Use caption transactions for subtitle tracks");
        return RunEdit(EditOperation.AddTrack, new() { kind = (int)media }, "").primary;
    }

    public void SetTrack(ulong track, TrackSwitch control, bool value)
    {
        var op = control switch
        {
            TrackSwitch.Locked => EditOperation.SetTrackLocked,
            TrackSwitch.Muted => EditOperation.SetTrackMuted,
            TrackSwitch.Solo => EditOperation.SetTrackSolo,
            _ => throw new ArgumentOutOfRangeException(nameof(control))
        };
        RunEdit(op, new() { a = track, enabled = value ? (byte)1 : (byte)0 }, "");
    }

    public void EditClips(ulong sequence, ulong[] selected, ClipAction action)
    {
        var available = Tracks(sequence).Where(t => t.Media != TrackMedia.Subtitle)
            .SelectMany(t => t.Blocks.Where(b => b.IsClip).Select(b => (Block: b, t.Locked)))
            .ToDictionary(x => x.Block.Id);
        var requested = selected.Distinct().ToArray();
        if (!requested.All(available.ContainsKey)) throw new InvalidOperationException("Missing clip");
        if (action == ClipAction.ToggleLinks && requested.Any(id => available[id].Locked))
            throw new InvalidOperationException("Cannot change links on locked tracks");
        var clips = requested.Where(id => !available[id].Locked).ToArray();
        if (clips.Length == 0) throw new InvalidOperationException("No unlocked clips");
        bool linking = action == ClipAction.ToggleLinks;
        if (!linking && action != ClipAction.ToggleEnabled) throw new ArgumentOutOfRangeException(nameof(action));
        bool linked = false;
        if (linking)
        {
            if (clips.Length < 2) throw new InvalidOperationException("Select at least two unlocked clips");
            // Quercus currently materializes all pairs for both link and unlink.
            if (clips.Length > 512) throw new InvalidOperationException("Select at most 512 clips for linking");
            var members = clips.ToHashSet();
            linked = !clips.All(id => LinkedBlocks(id).Count(members.Contains) == clips.Length - 1);
        }
        var operation = linking ? EditOperation.SetClipsLinked : EditOperation.SetBlocksEnabled;
        fixed (ulong* ids = clips)
            RunEdit(operation, new()
            {
                ids = (nint)ids, ids_len = (nuint)clips.Length,
                enabled = !available[clips[0]].Block.Enabled ? (byte)1 : (byte)0,
                linked = linked ? (byte)1 : (byte)0
            }, "");
    }

    public IReadOnlyList<ulong> LinkedBlocks(ulong block)
    {
        CheckAccess();
        int count = Native.block_link_count(project, block);
        var links = new List<ulong>();
        for (int i = 0; i < count; i++) links.Add(Native.block_link_at(project, block, i));
        return links;
    }

    /// <summary>Cut only targeted, unlocked A/V tracks in one history entry.
    /// Re-read live tracks to reject stale identities or intervening locks.</summary>
    public int SplitTargets(ulong sequence, IReadOnlySet<ulong> targets, long frame)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfNegative(frame);
        var rate = VideoSequences().Single(s => s.Id == sequence).FrameRate;
        var point = new Rational(checked(frame * rate.Denominator), rate.Numerator);
        var clips = TargetClips(Tracks(sequence), targets, point);
        if (clips.Length == 0) return 0;
        fixed (ulong* ids = clips)
            RunEdit(EditOperation.SplitClipsPreservingLinks, new()
            {
                ids = (nint)ids, ids_len = (nuint)clips.Length, in_ts = frame
            }, "");
        return clips.Length;
    }

    public static ulong[] TargetClips(IEnumerable<TimelineTrack> tracks, IReadOnlySet<ulong> targets, Rational point) =>
        tracks.Where(t => t.Media != TrackMedia.Subtitle && !t.Locked && targets.Contains(t.Id))
            .SelectMany(t => t.Blocks).Where(b => b.Spans(point)).Select(b => b.Id).ToArray();
}
