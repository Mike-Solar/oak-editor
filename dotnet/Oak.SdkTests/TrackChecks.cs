using Quercus;

internal static class TrackChecks
{
    public static void Peaks(string file)
    {
        var wave = Waveform.Extract(file);
        if (wave.Count != 188 || wave.Range(0, .01).High < .08 || wave.Range(.99, 1).Low > -.08)
            throw new Exception($"Unexpected 48 kHz tone envelope {wave.Count}");
        try { Waveform.Extract(file, 1); throw new Exception("Missing audio stream succeeded"); }
        catch (IOException) { }
    }

    public static void Run(string path)
    {
        using var session = EditorSession.Create();
        Peaks(path);
        var source = session.Import(path);
        var image = session.ThumbnailAsync(source, new(0, 1), 96, 48).GetAwaiter().GetResult();
        var rgba = image.Pixels.Span;
        int center = (24 * 96 + 48) * 4;
        if (image.IsPq || rgba.Length != 96 * 48 * 4 || !(rgba[center] > .5 && rgba[center + 2] < .3))
            throw new Exception($"Thumbnail color {rgba[center]} {rgba[center + 1]} {rgba[center + 2]}");
        try { session.ThumbnailAsync(source, new(0, 1), 513, 1); throw new Exception("Oversized thumbnail"); }
        catch (ArgumentOutOfRangeException) { }
        var seq = session.CreateSequence("Linked", 64, 32, new(30000, 1001));
        TimelineTrack Track(TrackMedia kind) => session.Tracks(seq).Single(t => t.Media == kind && t.Index == 0);
        foreach (var media in new[] { TrackMedia.Audio, TrackMedia.Video })
        {
            int count = session.Tracks(seq).Count;
            ulong added = session.AddTrack(media);
            if (session.Tracks(seq).Single(t => t.Id == added).Media != media) throw new Exception("Track type");
            EditHistory.Undo();
            if (session.Tracks(seq).Count != count) throw new Exception("Add track undo");
            EditHistory.Redo();
            if (session.Tracks(seq).Count != count + 1) throw new Exception("Add track redo");
        }
        try { session.AddTrack(TrackMedia.Subtitle); throw new Exception("Subtitle bypass"); }
        catch (ArgumentException) { }
        session.PlaceLinked(source, 0, 29);
        ulong audio = Track(TrackMedia.Audio).Id, video = Track(TrackMedia.Video).Id;
        var targets = new HashSet<ulong> { audio, video };
        session.SetTrack(audio, TrackSwitch.Muted, true);
        if (!Track(TrackMedia.Audio).Muted || session.MixAsync(seq, 0, 4800).Result.Any(x => x != 0))
            throw new Exception("Muted audio leaked");
        EditHistory.Undo();
        if (Track(TrackMedia.Audio).Muted || session.MixAsync(seq, 0, 4800).Result.Max() < .01)
            throw new Exception("Mute undo");
        float Red() => session.RenderAsync(seq, new(0, 1), 64, 32).GetAwaiter().GetResult().Pixels.Span[0];
        float visible = Red();
        session.SetTrack(video, TrackSwitch.Muted, true);
        if (visible < .05f || Red() >= .05f) throw new Exception($"Hidden video {visible}/{Red()}");
        EditHistory.Undo();
        if (Red() != visible) throw new Exception("Video output undo");
        ulong other = session.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Index == 1).Id;
        session.SetTrack(other, TrackSwitch.Solo, true);
        if (session.MixAsync(seq, 0, 4800).Result.Any(x => x != 0)) throw new Exception("Solo leaked A1");
        EditHistory.Undo();
        session.SetTrack(audio, TrackSwitch.Solo, true);
        if (!Track(TrackMedia.Audio).Solo || session.MixAsync(seq, 0, 4800).Result.Max() < .01) throw new Exception("Solo");
        EditHistory.Undo();
        try { session.SetTrack(video, TrackSwitch.Solo, true); throw new Exception("Video solo"); }
        catch (EditException) { }
        try { session.SetTrack(audio, (TrackSwitch)42, true); throw new Exception("Unknown flag"); }
        catch (ArgumentOutOfRangeException) { }
        try { session.SplitTargets(seq, targets, -1); throw new Exception("Negative split"); }
        catch (ArgumentOutOfRangeException) { }
        session.SetTrack(audio, TrackSwitch.Locked, true);
        if (!Track(TrackMedia.Audio).Locked || session.SplitTargets(seq, targets, 14) != 1 ||
            Track(TrackMedia.Audio).Blocks.Count != 1 || Track(TrackMedia.Video).Blocks.Count != 2)
            throw new Exception("Split locked track");
        EditHistory.Undo();
        EditHistory.Undo();
        long before = EditHistory.Position;
        if (session.SplitTargets(seq, new HashSet<ulong>(), 14) != 0 ||
            session.SplitTargets(seq, targets, 0) != 0 || session.SplitTargets(seq, targets, 29) != 0 ||
            EditHistory.Position != before) throw new Exception("No-op split history");
        void CheckPair(int count)
        {
            var v = Track(TrackMedia.Video).Blocks;
            var a = Track(TrackMedia.Audio).Blocks;
            if (a.Count != count || v.Count != count) throw new Exception("Pair count");
            for (int i = 0; i < count; i++)
            {
                if (v[i].Video is not { } picture || picture.Footage != source || picture.Width != 64 ||
                    picture.Height != 32 || !picture.MediaIn.Equals(v[i].Start) || a[i].Video != null)
                    throw new Exception($"Thumbnail mapping {i} {v[i].Video}");
                if (a[i].Audio is not { } sound || sound.Path != Path.GetFullPath(path) || sound.Speed != 1 || sound.Reversed ||
                    Math.Abs(sound.MediaIn - i * 14014.0 / 30000) > 1e-8 || v[i].Audio != null)
                    throw new Exception($"Source mapping {i} {a[i].Audio} vs {path}");
                if (session.LinkedBlocks(a[i].Id).Single() != v[i].Id ||
                    session.LinkedBlocks(v[i].Id).Single() != a[i].Id) throw new Exception("Missing link");
                if (i == 1 && (v[i].Start.Numerator * 30000 != 14014 * v[i].Start.Denominator ||
                    !v[i].Start.Equals(a[i].Start))) throw new Exception("Nonintegral cut lost precision");
            }
        }
        CheckPair(1);
        if (session.SplitTargets(seq, targets, 14) != 2 || EditHistory.Position != before + 1 ||
            session.SplitTargets(seq, targets, 14) != 0) throw new Exception("Paired cut history");
        CheckPair(2);
        EditHistory.Undo();
        CheckPair(1);
        EditHistory.Redo();
        CheckPair(2);
        var initial = Track(TrackMedia.Video).Blocks.ToArray();
        var sounds = Track(TrackMedia.Audio).Blocks.ToArray();
        var ids = initial.Select(b => b.Id).ToArray();
        var prior = session.PlanMove(seq, ids);
        session.AddTrack(TrackMedia.Video);
        try { prior.Apply(session, 5); throw new Exception("Added empty track ignored"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        var stale = session.PlanMove(seq, ids);
        session.SetTrack(audio, TrackSwitch.Locked, true);
        try { stale.Apply(session, 5); throw new Exception("Stale move"); }
        catch (InvalidOperationException) { }
        try { session.PlanMove(seq, ids); throw new Exception("Locked follower moved"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        var plan = session.PlanMove(seq, ids);
        long position = EditHistory.Position;
        if (plan.Moving.Count != 4) throw new Exception("Missing linked group");
        void Validate(long delta)
        {
            var v = Track(TrackMedia.Video).Blocks;
            var a = Track(TrackMedia.Audio).Blocks;
            if (v.Count != 2 || a.Count != 2) throw new Exception("Overwritten neighbor");
            for (int i = 0; i < 2; i++)
            {
                long first = (delta + i * 14) * 1001;
                if (v[i].Id != initial[i].Id || a[i].Id != sounds[i].Id ||
                    first * v[i].Start.Denominator != v[i].Start.Numerator * 30000 ||
                    !v[i].Start.Equals(a[i].Start) || v[i].Video != initial[i].Video ||
                    a[i].Audio?.MediaIn != sounds[i].Audio?.MediaIn ||
                    session.LinkedBlocks(a[i].Id).Single() != v[i].Id || session.LinkedBlocks(v[i].Id).Single() != a[i].Id)
                    throw new Exception($"Move drift {delta} at {i}: {v[i]} {a[i]}");
            }
        }
        plan.Apply(session, 0);
        if (EditHistory.Position != position) throw new Exception("No-op move history");
        plan.Apply(session, 5);
        if (EditHistory.Position != position + 1) throw new Exception("Group move history");
        Validate(5);
        EditHistory.Undo();
        Validate(0);
        EditHistory.Redo();
        Validate(5);
        session.PlanMove(seq, ids).Apply(session, -5);
        Validate(0);
        EditHistory.Clear();
        Console.WriteLine("PASS: track switches, mute output, exact targeted split, bidirectional links and redo");
    }
}
