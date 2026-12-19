using Quercus;

internal static class AudioEffectChecks
{
    public static void Run(EditorSession editor, ulong seq)
    {
        var track = editor.Tracks(seq).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0);
        var clip = track.Blocks[0].Id;
        AudioChain Read() => editor.AudioEffects(seq, clip);
        float Peak() => editor.MixAsync(seq, 0, 4800).GetAwaiter().GetResult().Max();
        float dry = Peak();
        if (!float.IsFinite(dry) || dry < .01f) throw new Exception("Missing dry signal");
        void Expect(double fraction)
        {
            double ratio = Peak() / dry;
            if (!double.IsFinite(ratio) || Math.Abs(ratio - fraction) > .001)
                throw new Exception($"Unexpected audio gain {ratio}, expected {fraction}");
        }
        long before = EditHistory.Position;
        var stale = Read();
        const string volume = "org.olivevideoeditor.Olive.volume";
        editor.AppendAudio(stale, volume);
        try { editor.AppendAudio(stale, volume); throw new Exception("Stale chain"); }
        catch (InvalidOperationException) {}
        // Undo followed by a different edit can reuse the very same history index.
        // An old inspector must not be allowed to remove the replacement effect.
        void Diverge(Action first, Action replacement)
        {
            long start = EditHistory.Position;
            first();
            if (EditHistory.Position != start + 1) throw new Exception("Expected one audio edit");
            var previous = Read();
            EditHistory.Undo();
            replacement();
            if (EditHistory.Position != start + 1) throw new Exception("Expected a reused history index");
            try { editor.RemoveAudio(previous, 0); throw new Exception("Removed replacement effect"); }
            catch (InvalidOperationException) {}
            if (EditHistory.Position != start + 1) throw new Exception("Rejected edit changed history");
            EditHistory.Undo();
            if (EditHistory.Position != start) throw new Exception("Unexpected branch undo");
        }
        const string pan = "org.olivevideoeditor.Olive.pan";
        // Muting advances history without changing the effect chain.
        void Mute() => editor.SetTrack(track.Id, TrackSwitch.Muted, true);
        Diverge(() => editor.AppendAudio(Read(), pan), Mute);
        Diverge(() => editor.AppendAudio(Read(), pan), () => editor.AppendAudio(Read(), volume));
        Diverge(() => editor.EnableAudio(Read(), 0, false), Mute);
        Diverge(() => editor.SetAudioValue(Read(), 0, "volume_in", .2), () => editor.SetAudioValue(Read(), 0, "volume_in", .6));
        Diverge(() => editor.AudioKey(Read(), 0, new(0, 1), .2), () => editor.AudioKey(Read(), 0, new(0, 1), .8));
        Expect(1);
        editor.EnableAudio(Read(), 0, true);
        try { editor.AppendAudio(Read(), "unknown"); throw new Exception("Unknown effect"); }
        catch (ArgumentException) {}
        try { editor.AudioKey(Read(), 0, new(0, 1), .75, (CurveMode)99); throw new Exception("Unknown curve"); }
        catch (ArgumentOutOfRangeException) {}
        if (EditHistory.Position != before + 1) throw new Exception("Unexpected audio edit");
        editor.SetAudioValue(Read(), 0, "volume_in", .25);
        Expect(.25);
        editor.EnableAudio(Read(), 0, false);
        Expect(1);
        EditHistory.Undo();
        Expect(.25);
        editor.SetTrack(track.Id, TrackSwitch.Locked, true);
        try { editor.RemoveAudio(Read(), 0); throw new Exception("Locked edit"); }
        catch (InvalidOperationException) {}
        EditHistory.Undo();
        editor.AudioKey(Read(), 0, new(0, 1), .5, CurveMode.Hold);
        editor.AudioKey(Read(), 0, new(1, 2), .75);
        Expect(.5);
        try { editor.SetAudioValue(Read(), 0, "volume_in", .8); throw new Exception("Ignored automation"); }
        catch (InvalidOperationException) {}
        editor.AppendAudio(Read(), pan);
        editor.MoveAudio(Read(), 0, 1);
        var lane = Read().Effects[1].Keys;
        if (lane.Count != 2 || lane[0].Mode != CurveMode.Hold || lane[1].Value != "0.75")
            throw new Exception("Automation after reorder");
        Expect(.5);
        EditHistory.Undo();
        if (!lane.SequenceEqual(Read().Effects[0].Keys)) throw new Exception("Lost lane");
        editor.RemoveAudio(Read(), 1);
        var folder = Directory.CreateTempSubdirectory();
        try
        {
            string path = Path.Combine(folder.FullName, "audio.ove");
            editor.Save(path);
            using var reopened = EditorSession.Open(path);
            var s = reopened.VideoSequences().Single().Id;
            var id = reopened.Tracks(s).Single(t => t.Media == TrackMedia.Audio && t.Blocks.Count > 0).Blocks[0].Id;
            var saved = reopened.AudioEffects(s, id).Effects.Single();
            if (saved.Values["volume_in"] != .25 || !lane.SequenceEqual(saved.Keys))
                throw new Exception("Audio value lost");
        }
        finally { folder.Delete(true); }
        editor.AudioKey(Read(), 0, new(2, 4), .125, CurveMode.Bezier);
        if (Read().Effects.Single().Keys.Count != 2) throw new Exception("Duplicate audio keys");
        editor.AudioKey(Read(), 0, new(2, 4), null);
        editor.AudioKey(Read(), 0, new(0, 2), null);
        Expect(.25);
        try { editor.AudioKey(Read(), 0, new(1, 2), null); throw new Exception("Removed missing key"); }
        catch (ArgumentException) {}
        editor.RemoveAudio(Read(), 0);
        Expect(1);
        foreach (var type in AudioChain.Types)
        {
            editor.AppendAudio(Read(), type);
            foreach (var control in AudioChain.Controls(type))
            {
                if (Read().Effects.Single().Values[control.Id] != control.Default) throw new Exception(control.Id);
                editor.SetAudioValue(Read(), 0, control.Id, control.Minimum);
                if (Read().Effects.Single().Values[control.Id] != control.Minimum) throw new Exception(control.Id);
            }
            editor.RemoveAudio(Read(), 0);
        }
        while (EditHistory.Position > before) EditHistory.Undo();
        if (Read().Effects.Count != 0) throw new Exception("Audio undo");
        Console.WriteLine("AUDIO_EFFECTS_OK");
    }
}
