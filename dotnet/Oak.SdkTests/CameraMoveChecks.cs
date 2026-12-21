using Quercus;
internal static partial class CameraChecks
{
    public static void CheckMoves(string folder)
    {
        using var session = EditorSession.Create();
        // Camera zero starts one second later. Each source second has a unique luma and tone.
        var sources = new[] { session.Import(Path.Combine(folder, "angle0.mkv")), session.Import(Path.Combine(folder, "angle1.mkv")) };
        var seq = session.CreateSequence("Cameras", 96, 64, new(30, 1));
        var clip = session.CreateMulticam(seq, sources, "Live", [1, 0]);
        void Check(int tick, int angle, int second)
        {
            var time = new Rational(tick * 4 + 1, 4);
            var camera = session.CameraAt(seq, time)!;
            float Code(Task<DisplayFrame> f) => f.GetAwaiter().GetResult().Pixels.Span[501];
            float v = Code(session.RenderAsync(seq, time, 96, 64));
            float wall = Code(session.RenderAngleAsync(camera, camera.Angles[angle], time, 96, 64));
            float expected = Code(session.RenderAsync(sources[angle], new(second * 4 + 1, 4), 96, 64));
            var pcm = session.MixAsync(seq, tick * 48000 + 12000, 4800).GetAwaiter().GetResult();
            int cycles = 0;
            for (int i = 2; i < pcm.Length; i += 2) if (pcm[i - 2] <= 0 && pcm[i] > 0) cycles++;
            if (camera.Current != angle || !(Math.Abs(v - expected) < .002 && Math.Abs(wall - expected) < .002) || Math.Abs(cycles - (30 + 10 * second + angle * 5)) > 1)
                throw new Exception($"t={tick} angle={camera.Current} v={v} wall={wall} expected={expected} cycles={cycles} expect={30 + 10 * second + angle * 5}");
        }
        session.PlanMove(seq, [clip]).Apply(session, 30);
        Check(2, 0, 0);
        session.PlanMove(seq, [clip]).Apply(session, -30);
        session.PlanTrim(seq, clip, true).Apply(session, 60);
        session.PlanMove(seq, [clip]).Apply(session, -60);
        Check(0, 0, 1);
        EditHistory.Undo(); EditHistory.Undo();

        // Cut inside the opening silence, then alternate cameras across multiple cuts.
        session.SwitchAngle(seq, new(1, 2), 1, true);
        session.SwitchAngle(seq, new(2, 1), 0, true);
        session.SwitchAngle(seq, new(3, 1), 1, true);
        session.SwitchAngle(seq, new(4, 1), 0, true);
        Check(1, 1, 1); Check(2, 0, 1); Check(3, 1, 3); Check(4, 0, 3);
        var first = session.CameraAt(seq, new(1, 1))!.Clip;
        session.DeleteClips(seq, [clip, first]);
        var rest = session.Tracks(seq).Where(t => t.Media == TrackMedia.Video).SelectMany(t => t.Blocks).Select(b => b.Id);
        session.PlanMove(seq, rest).Apply(session, -60);
        Check(0, 0, 1); Check(1, 1, 3);
        EditHistory.Undo(); EditHistory.Undo();
        session.DeleteClips(seq, [clip, first], true);
        Check(0, 0, 1); Check(1, 1, 3); Check(2, 0, 3);
        session.SwitchAngle(seq, new(5, 2), 1, true);
        Check(3, 1, 5);
        var moved = session.Tracks(seq).Single(t => t.Media == TrackMedia.Video && t.Index == 0).Blocks.First();
        if (moved.Video is not { } thumb || thumb.Footage != sources[0] || !thumb.MediaIn.Equals(new Rational(1, 1)))
            throw new Exception("Camera thumbnail does not match the visible source");
        var bytes = session.CaptureOve();
        // A title forces graph rendering instead of the simple montage path.
        session.PlaceTitle(seq, null, 0, 120, ".");
        Check(0, 0, 1); Check(1, 1, 3); Check(2, 0, 3);
        var source = session.CameraAt(seq, new(1, 1))!.SourceSequence;
        var host = session.CreateSequence("Drop", 96, 64, new(30, 1));
        var lane = session.Tracks(host).First(t => t.Media == TrackMedia.Video);
        var empty = session.ReadCaptions(host);
        var captions = empty.AddTrack("Captions").Insert(0, 0, 10, "Before camera");
        session.ReplaceCaptions(host, empty, captions);
        var history = EditHistory.Position;
        session.PlaceSequence(host, source, lane.Id, 30, 210);
        var video = session.CameraAt(host, new(1, 1))!;
        var sound = session.LinkedBlocks(video.Clip).Single();
        if (video.Current != 1 || EditHistory.Position != history + 1)
            throw new Exception("Drop did not use first available camera in one command");
        EditHistory.Undo();
        if (session.Tracks(host).SelectMany(t => t.Blocks).Any(b => b.IsClip)
            || session.ReadCaptions(host).Tracks.Count != 1) throw new Exception("Camera undo crossed captions");
        EditHistory.Undo();
        if (session.ReadCaptions(host).Tracks.Count != 0) throw new Exception("Caption undo");
        EditHistory.Redo(); EditHistory.Redo();
        session.EditClips(host, [video.Clip, sound], ClipAction.ToggleLinks);
        session.DeleteClips(host, [sound]);
        session.RestoreCameraAudio(host, [video.Clip]);
        EditHistory.Undo();
        if (!session.CanRestoreCameraAudio(host, [video.Clip])) throw new Exception("Restore undo");
        EditHistory.Redo();
        if (session.CanRestoreCameraAudio(host, [video.Clip])) throw new Exception("Duplicate camera sound");
        float Sample() => session.RenderAsync(host, new(9, 4), 96, 64).GetAwaiter().GetResult().Pixels.Span[501];
        var baseline = Sample();
        var grade = session.InsertEffect(session.Graph(host, video.Clip), "org.olivevideoeditor.Olive.ociogradingtransformlinear");
        if (!(baseline > .001 && Math.Abs(Sample() - baseline) < .002))
            throw new Exception($"Camera black under grade {baseline} -> {Sample()}");
        session.SetParameter(session.Graph(host, video.Clip), grade, "ocio_grading_primary_exposure", -1, "1 0 0 0");
        if (!(Sample() > baseline + .001)) throw new Exception("Camera grade bypassed");
        session.SwitchAngle(host, new(2, 1), 0, false);
        if (!session.Tracks(host).SelectMany(t => t.Blocks).Any(b => b.Audio != null && b.FootageId == sources[0]))
            throw new Exception("Camera sound did not follow through effect");
        using (var snapshot = EditorSession.RestoreOve(session.CaptureOve()))
        {
            var id = snapshot.VideoSequences().Single(s => s.Name == "Drop").Id;
            if (snapshot.ReadCaptions(id).Tracks.Single().Cues.Single().Text != "Before camera"
                || snapshot.CameraAt(id, new(2, 1))?.Current != 0)
                throw new Exception("Lost camera or caption in snapshot");
        }
        EditHistory.Clear();
        using var restored = EditorSession.RestoreOve(bytes);
        var saved = restored.VideoSequences().Single(s => s.Name == "Cameras").Id;
        var p = restored.RenderAsync(saved, new(1, 4), 96, 64).GetAwaiter().GetResult().Pixels.Span[501];
        var reference = session.RenderAsync(sources[0], new(5, 4), 96, 64).GetAwaiter().GetResult().Pixels.Span[501];
        if (!(Math.Abs(p - reference) < .002)) throw new Exception("Camera time lost on reopen");
        Console.WriteLine("CAMERA_MOVES_OK");
    }
}
