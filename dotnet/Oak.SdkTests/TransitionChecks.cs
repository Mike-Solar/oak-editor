using Quercus;

internal static class TransitionChecks
{
    internal static void Run(string path)
    {
        using var session = EditorSession.Create();
        var source = session.Import(path);
        var sequence = session.CreateSequence("Transition tests", 64, 32, new(30, 1));
        session.PlaceVideo(source, 0, 0, 12);
        session.PlaceVideo(source, 0, 12, 24);
        TimelineTrack Lane() => session.Tracks(sequence).Single(t => t.Media == TrackMedia.Video && t.Index == 0);
        var before = Lane().Blocks.ToArray();
        var clips = Lane().Blocks.Where(b => b.IsClip).Select(b => b.Id).ToArray();
        long initial = EditHistory.Position;
        var id = session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.Wipe);
        TransitionInfo Info() => Lane().Blocks.Single(b => b.Id == id).Transition!;
        if (EditHistory.Position != initial + 1 || Info().Style != TransitionStyle.Wipe ||
            Info().Previous != clips[0] || Info().Next != clips[1]) throw new Exception("Transition insertion");
        session.EditTransition(sequence, id, Info() with { Style = TransitionStyle.DipToWhite });
        var pixel = session.RenderAsync(sequence, new(12, 30), 64, 32).GetAwaiter().GetResult().Pixels.Span;
        if (!(pixel[0] >= .98f && pixel[1] >= .98f && pixel[2] >= .98f && pixel[3] >= .98f))
            throw new Exception($"Missing white midpoint {pixel[0]} {pixel[1]} {pixel[2]} {pixel[3]}");
        if (Environment.GetEnvironmentVariable("OAK_TRANSITION_EXPORT") is { } destination)
            session.ExportAsync(sequence, destination, ExportPreset.H264, false).GetAwaiter().GetResult();
        EditHistory.Undo();
        session.EditTransition(sequence, id, Info() with { Left = new(2, 30), Right = new(4, 30), Style = TransitionStyle.Iris });
        var updated = Info();
        if (updated.Style != TransitionStyle.Iris || updated.Left.Numerator * 15 != updated.Left.Denominator ||
            updated.Right.Numerator * 15 != updated.Right.Denominator * 2) throw new Exception("Transition style or length");
        session.EditTransition(sequence, id, null);
        if (!Lane().Blocks.Select(b => (b.Id, b.Start, b.End)).SequenceEqual(before.Select(b => (b.Id, b.Start, b.End)))) throw new Exception("Transition removal damaged clips");
        EditHistory.Undo();
        if (Info() != updated) throw new Exception("Transition removal undo");
        EditHistory.Undo();
        if (Info().Style != TransitionStyle.Wipe) throw new Exception("Transition style undo");
        EditHistory.Undo();
        if (EditHistory.Position != initial || Lane().Blocks.Count != 2) throw new Exception("Transition creation undo");
        foreach (bool head in new[] { true, false })
        {
            id = session.AddTransition(sequence, head ? 0 : clips[1], head ? clips[0] : 0, new(3, 30), TransitionStyle.Fade);
            if (Info().Style != TransitionStyle.Fade || (head ? Info().Left : Info().Right).Numerator != 0)
                throw new Exception("Edge transition");
            session.EditTransition(sequence, id, null);
            if (Lane().Blocks.Count != 2) throw new Exception("Remove edge transition");
            EditHistory.Undo();
            if (Info().Style != TransitionStyle.Fade) throw new Exception("Restore edge transition");
            EditHistory.Undo();
        }
        session.SetTrack(Lane().Id, TrackSwitch.Locked, true);
        try { session.AddTransition(sequence, clips[0], clips[1], new(3, 30), TransitionStyle.Push); throw new Exception("Locked transition"); }
        catch (InvalidOperationException) { }
        EditHistory.Undo();
        session.AddTransition(sequence, clips[0], clips[1], new(2, 30), TransitionStyle.Zoom);
        using var restored = EditorSession.RestoreOve(session.CaptureOve());
        var restoredId = restored.VideoSequences().Single().Id;
        var block = restored.Tracks(restoredId).SelectMany(t => t.Blocks).Single(b => b.Transition != null);
        if (block.Transition!.Style != TransitionStyle.Zoom) throw new Exception("Transition persistence");
        restored.EditTransition(restoredId, block.Id, block.Transition with { Style = TransitionStyle.Slide });
        Console.WriteLine("TRANSITIONS_OK");
    }
}
