using Quercus;

internal static class ExportChecks
{
    private sealed class CancelOnProgress(CancellationTokenSource cancel) : IProgress<double>
    {
        public void Report(double value)
        {
            if (value is not (>= 0 and <= 1)) throw new Exception("Export progress");
            cancel.Cancel();
        }
    }

    internal static void Run(string source, string destination)
    {
        try
        {
            using var session = EditorSession.Create();
            ulong empty = session.CreateSequence("empty", 640, 360, new(30, 1));
            var spare = session.CreateSequence("spare", 64, 32, new(30, 1));
            var title = session.PlaceTitle(spare, null, 0, 30, "spare");
            var effect = session.InsertEffect(session.Graph(spare, title), "org.olivevideoeditor.Olive.opacity");
            ulong sequence = session.CreateSequence("output", 640, 360, new(30, 1));
            // Leave a vacant graph slot before the requested sequence.
            session.ChangeEffect(session.Graph(spare, title), effect, EditOperation.EffectRemove);
            session.Import(Path.GetFullPath(source));
            var footage = session.MediaItems().Single();
            session.SelectSequence(sequence);
            session.PlaceLinked(footage.Id, 0, 30);
            session.PlaceTitle(sequence, null, 20, 25, "Oak title");
            void Expect<T>(Action test) where T : Exception
            {
                try { test(); }
                catch (T) { return; }
                throw new Exception($"Expected {typeof(T)}");
            }
            string video = destination + ".mp4";
            Expect<ArgumentException>(() => session.ExportAsync(sequence, video, ExportPreset.Wave, false));
            Expect<InvalidOperationException>(() => session.ExportAsync(empty, video, ExportPreset.H264, false));
            using var cancel = new CancellationTokenSource();
            Expect<OperationCanceledException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, false,
                new CancelOnProgress(cancel), cancel.Token).GetAwaiter().GetResult());
            Expect<OperationCanceledException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, false, null, cancel.Token));
            if (File.Exists(video)) throw new Exception("Partial export");
            var original = session.ReadCaptions(sequence);
            var captions = original.AddTrack("Titles", "en").Insert(0, 0, 15, "Oak export");
            session.ReplaceCaptions(sequence, original, captions);
            session.ExportAsync(sequence, destination + "-clean.mp4", ExportPreset.H264, false).GetAwaiter().GetResult();
            var work = session.ExportAsync(sequence, video, ExportPreset.H264, true);
            session.ReplaceCaptions(sequence, captions, original);
            work.GetAwaiter().GetResult();
            Expect<IOException>(() => session.ExportAsync(sequence, video, ExportPreset.H264, true));
            session.ExportAsync(sequence, destination + ".wav", ExportPreset.Wave, false).GetAwaiter().GetResult();
            Console.WriteLine("EXPORT_OK");
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Shutdown after export"); }
    }
}
