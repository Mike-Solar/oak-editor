namespace Quercus;

public enum TrackMedia { Video, Audio, Subtitle }
public sealed record TimelineBlock(ulong Id, string Name, Rational Start, Rational End);
public sealed record TimelineTrack(ulong Id, TrackMedia Media, int Index, IReadOnlyList<TimelineBlock> Blocks);

public sealed unsafe partial class EditorSession
{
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
                    if (Native.node_kind(project, block) == 6) continue; // Gap
                    string name = NodeLabel(block);
                    ulong footage = Native.block_footage(project, block);
                    if (name.Length == 0 && Native.footage_filename(project, footage, null, 0) > 0)
                        name = Path.GetFileName(FootagePath(footage));
                    blocks.Add(new(block, name, Native.block_in(project, block), Native.block_out(project, block)));
                }
                tracks.Add(new(track, (TrackMedia)kind, j, blocks));
            }
        }
        return tracks;
    }
}
