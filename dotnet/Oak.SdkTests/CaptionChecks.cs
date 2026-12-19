using Quercus;

internal static class CaptionChecks
{
    public static void Run()
    {
        using var session = EditorSession.Create();
        ulong seq = session.CreateSequence("Captions", 640, 360, new(30000, 1001));
        try { session.ReadCaptions(0); throw new Exception("Invalid caption sequence"); }
        catch (InvalidDataException) { }
        var empty = session.ReadCaptions(seq);
        var pair = empty.AddTrack("字幕", "zh-Hans", 1).AddTrack("English", "en")
            .Insert(0, 0, 15, "A 上方").Insert(1, 0, 30, "B Bottom");
        long before = EditHistory.Position;
        session.ReplaceCaptions(seq, empty, pair);
        try { session.ReplaceCaptions(seq, empty, pair); throw new Exception("Stale overwrite"); }
        catch (InvalidOperationException) { }
        var current = session.ReadCaptions(seq);
        if (EditHistory.Position != before + 1 || current.Tracks.Count != 2 ||
            session.Tracks(seq).Count(t => t.Media == TrackMedia.Subtitle) != 2 ||
            current.Tracks[0].Cues[0] != pair.Tracks[0].Cues[0]) throw new Exception("Caption transaction");
        void Check(int tick, bool top, bool bottom)
        {
            var frame = session.RenderAsync(seq, new(tick * 1001, 30000), 640, 360).GetAwaiter().GetResult();
            bool Lit(int half)
            {
                var data = frame.Pixels.Span;
                for (int p = half * data.Length / 2; p < (half + 1) * data.Length / 2; p += 4)
                    if (data[p] > .05f) return true;
                return false;
            }
            if (Lit(0) != top || Lit(1) != bottom)
                throw new Exception($"Caption pixels at {tick}: {Lit(0)} {Lit(1)}");
        }
        Check(14, true, true);
        Check(15, false, true);
        session.ReplaceCaptions(seq, current, current.Configure(1, false, true, 7));
        Check(0, true, false);
        EditHistory.Undo();
        Check(0, true, true);
        EditHistory.Redo();
        Check(0, true, false);
        using var copy = EditorSession.RestoreOve(session.CaptureOve());
        var tracks = copy.ReadCaptions(copy.VideoSequences().Single().Id).Tracks;
        if (!tracks[1].Locked || tracks[1].Visible || tracks[0].Id != current.Tracks[0].Id ||
            tracks[1].Cues.Single().Text != "B Bottom") throw new Exception("Caption restore");
        EditHistory.Clear();
        Console.WriteLine("PASS: simultaneous caption planes, boundary, visibility, history, persistence");
    }
}
