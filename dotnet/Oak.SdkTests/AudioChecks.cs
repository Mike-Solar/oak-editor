using Quercus;

internal static class AudioChecks
{
    public static void Run(string file)
    {
        using var session = EditorSession.Create();
        var footage = session.Import(file);
        var source = session.MixAsync(footage, 0, 4800).GetAwaiter().GetResult();
        var sequence = session.CreateSequence("Audio", 64, 32, new(30, 1));
        long before = EditHistory.Position;
        session.PlaceLinked(footage, 0, 30);
        if (EditHistory.Position != before + 1) throw new Exception("Split linked history");
        EditHistory.Undo();
        if (session.SequenceLength(sequence).Numerator != 0) throw new Exception("Linked undo");
        EditHistory.Redo();
        var mix = session.MixAsync(sequence, 0, 4800).GetAwaiter().GetResult();
        Console.WriteLine($"source={source.Max()} mix={mix.Max()}");
        if (source.Max() < 0.01f || mix.Max() < 0.01f) throw new Exception("Silent audio");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
        {
            using var output = new AudioOutput();
            output.Stop();
            output.Push(source);
            output.Push(mix);
            for (int i = 0; i < 200 && output.QueuedFrames > 0; i++) Thread.Sleep(10);
            Console.WriteLine($"clock={output.Seconds} queued={output.QueuedFrames}");
            if (output.Seconds < 0.19 || output.QueuedFrames != 0) throw new Exception("No device clock");
            output.Stop();
            if (output.QueuedFrames != 0 || output.Seconds >= 0) throw new Exception("Output did not stop");
        }
        EditHistory.Clear();
    }
}
