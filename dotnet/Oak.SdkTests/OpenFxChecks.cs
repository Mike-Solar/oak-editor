using Quercus;

internal static class OpenFxChecks
{
    public static void Run(string worker)
    {
        try
        {
            if (EditorSession.EnableOpenFx(worker) < 1) throw new Exception("No plugins");
            var items = EditorSession.VideoEffects();
            const string plugin = "org.quercus.test-plugin";
            var type = items.Single(t => t.Id == plugin);
            if (items.Any(t => t.Id == plugin + ".metadata.generator" || t.Id == plugin + ".metadata.transition"))
                throw new Exception("Non-filter OFX contexts in video stack");
            try { EditorSession.EnableOpenFx(worker); throw new Exception("Second host"); }
            catch (InvalidOperationException) { }
            using var session = EditorSession.Create();
            ulong sequence = session.CreateSequence("OFX", 64, 32, new(30, 1));
            var clip = session.PlaceTitle(sequence, null, 0, 60, "Test");
            var duration = session.PublishOpenFxProject(sequence);
            if (duration != 2) throw new Exception($"OFX duration {duration}");
            EditorSession.PublishOpenFxTime(.5, duration);
            if (EditorSession.TakeOpenFxSeek() != null) throw new Exception("Unrequested seek");
            EffectGraph Read() => session.Graph(sequence, clip);
            var node = session.InsertEffect(Read(), type.Id);
            float Pixel()
            {
                var frame = session.RenderAsync(sequence, new(1, 2), 64, 32).GetAwaiter().GetResult();
                var rgba = frame.Pixels.Span;
                for (int i = 0; i < rgba.Length; i += 4)
                    if (!(Math.Abs(rgba[i] - rgba[0]) < .0001 && Math.Abs(rgba[i + 1] - rgba[0]) < .0001 &&
                        Math.Abs(rgba[i + 2] - rgba[0]) < .0001 && rgba[i + 3] == 1))
                        throw new Exception("Expected a uniform opaque gray OFX result");
                return rgba[0];
            }
            float initial = Pixel();
            session.SetParameter(Read(), node, "gain", -1, "0.25");
            session.SetParameter(Read(), node, "animatedGain", -1, "0.5", new Rational(1, 2));
            var fields = session.Parameters(Read(), node);
            if (fields.Single(f => f.Id == "gain").Value != "0.25" ||
                fields.Single(f => f.Id == "animatedGain").Keys.Single().Value != "0.5" ||
                !(initial is > .925f and < .928f && Math.Abs(Pixel() - 1) < .0001))
                throw new Exception("OFX gain or keyframe");
            EditHistory.Undo();
            EditHistory.Undo();
            if (Math.Abs(Pixel() - initial) > .0001) throw new Exception("Undo OFX");
            EditHistory.Redo();
            EditHistory.Redo();
            using var reopened = EditorSession.RestoreOve(session.CaptureOve());
            var seq = reopened.VideoSequences().Single().Id;
            var id = reopened.Tracks(seq).SelectMany(t => t.Blocks).Single(b => b.IsClip).Id;
            var graph = reopened.Graph(seq, id);
            var saved = reopened.Parameters(graph, graph.Effects.Single());
            if (saved.Single(f => f.Id == "gain").Value != "0.25" ||
                saved.Single(f => f.Id == "animatedGain").Keys.Single().Value != "0.5")
                throw new Exception("Lost OFX parameter");
            session.PublishOpenFxProject(null);
            Console.WriteLine("OPENFX_SDK_OK");
        }
        finally
        {
            if (!EngineLifetime.Shutdown()) throw new Exception("OFX shutdown failed");
        }
    }
}
