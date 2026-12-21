using Quercus;

internal static class BinRoutingChecks
{
    internal static void Run(string mono, string stereo, string output)
    {
        using var session = EditorSession.Create();
        ulong a = session.Import(mono), b = session.Import(stereo);
        try { session.EditBin([ulong.MaxValue], null, false); throw new Exception("Unknown entry"); }
        catch (ArgumentException) { }
        var folder = session.AddFolder("Audio", null);
        var child = session.AddFolder("Take 1", folder);
        session.EditBin([a,b], child, false);
        if (session.BinEntries().Count(e => e.Parent == child) != 2) throw new Exception("Folder membership");
        try { session.EditBin([folder], child, false); throw new Exception("Folder cycle"); }
        catch (EditException) { }
        try { session.EditBin([a,folder], null, true); throw new Exception("Removed nonempty folder"); }
        catch (EditException) { }
        if (!session.BinEntries().Any(e => e.Id == a)) throw new Exception("Partial bin removal");
        session.EditBin([a,b], null, true);
        if (session.MediaItems().Count != 0 || !File.Exists(mono) || !File.Exists(stereo))
            throw new Exception("Project-only removal");
        EditHistory.Undo();
        var seq = session.CreateSequence("Mix", 128, 72, new(30, 1));
        ulong clip = session.PlaceAudio(a, 0, 0, 30);
        session.DeleteClips(seq, [clip]);
        if (session.Tracks(seq).SelectMany(t => t.Blocks).Any(c => c.IsClip) || session.SequenceLength(seq).Numerator != 0)
            throw new Exception("Final clip did not leave a zero-length sequence");
        EditHistory.Undo();
        try { session.EditBin([a], null, true); throw new Exception("Removed used media"); }
        catch (EditException) { }
        if (session.AudioRouting(a).Inputs != 1 || session.AudioRouting(b).Inputs != 2) throw new Exception("Channel probe");
        session.SetAudioRouting(a, new(1, 2, [1, 1], false));
        void Check(ulong id, double ratio)
        {
            var pcm = session.MixAsync(id, 0, 4800).GetAwaiter().GetResult();
            if (pcm.Max() < .02) throw new Exception("Missing signal");
            for (int i=0;i<pcm.Length;i+=2)
                if (Math.Abs(pcm[i+1]-pcm[i]*ratio) > .0002) throw new Exception($"Routing {id} {pcm[i]} {pcm[i+1]}");
        }
        Check(a, 1);
        Check(seq, 1);
        session.SetAudioRouting(a, new(1, 2, [1, -.5], false));
        Check(seq, -.5);
        EditHistory.Undo();
        Check(seq, 1);
        EditHistory.Redo();
        Check(seq, -.5);
        session.SetAudioRouting(b, new(2, 2, [0, 1, 0, 1], false));
        Check(b, 1);
        session.ExportAsync(seq, output, ExportPreset.Wave, false).GetAwaiter().GetResult();
        var saved = session.CaptureOve();
        // Only the sixth channel has signal. A premature stereo downmix would lose it.
        ulong surround = session.Import(Path.Combine(Path.GetDirectoryName(mono)!, "surround.wav"));
        if (session.AudioRouting(surround).Inputs != 6) throw new Exception("Surround channel count");
        session.SetAudioRouting(surround, new(6, 2, [0,0,0,0,0,1, 0,0,0,0,0,-.25], false));
        Check(surround, -.25);
        session.SetAudioRouting(surround, session.AudioRouting(surround) with { Automatic = true });
        if (!session.AudioRouting(surround).Automatic) throw new Exception("Reset routing");
        ulong picture = session.Import(Path.Combine(Path.GetDirectoryName(mono)!, "av-bin.mkv"));
        var videoSeq = session.CreateSequence("Video", 128, 72, new(30, 1));
        ulong single = session.PlaceVideo(picture, 0, 0, 30);
        session.DeleteClips(videoSeq, [single]);
        if (session.SequenceLength(videoSeq).Numerator != 0) throw new Exception("Last video clip");
        session.PlaceLinked(picture, 0, 30);
        var linked = session.Tracks(videoSeq).SelectMany(t => t.Blocks).Where(t => t.IsClip).ToArray();
        if (linked.Length != 2) throw new Exception("Expected a linked pair");
        session.DeleteClips(videoSeq, [linked[0].Id]);
        if (session.SequenceLength(videoSeq).Numerator != 0) throw new Exception("Last linked pair");
        EditHistory.Undo();
        var target = session.CreateSequence("Nested", 128, 72, new(30, 1));
        var lane = session.Tracks(target).First(t => t.Media == TrackMedia.Video);
        session.PlaceSequence(target, videoSeq, lane.Id, 3, 30);
        if (Oak.Application.FrameTime.Count(session.SequenceLength(target), new Rational(30, 1)) != 33) throw new Exception($"Nested sequence placement {session.SequenceLength(target)}");
        try { session.EditBin([videoSeq], null, true); throw new Exception("Nested sequence removed"); }
        catch (EditException) { }
        EditHistory.Undo();
        if (session.SequenceLength(target).Numerator != 0) throw new Exception("Nested sequence undo");
        EditHistory.Clear();
        using var reopened = EditorSession.RestoreOve(saved);
        var src = reopened.MediaItems().Single(f => f.Path == Path.GetFullPath(mono));
        if (reopened.AudioRouting(src.Id).Gains[1] != -.5 ||
            reopened.BinEntries().Single(e=>e.Id==src.Id).Parent == null) throw new Exception("Bin/routing round-trip");
        Console.WriteLine("BIN_ROUTING_OK");
    }
}
