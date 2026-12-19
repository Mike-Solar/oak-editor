using Quercus;

internal static class CameraChecks
{
    public static void Run(string first, string second)
    {
        using var session = EditorSession.Create();
        ulong a = session.Import(first), b = session.Import(second);
        ulong host = session.CreateSequence("Program", 64, 32, new(30, 1));
        var time = new Rational(1, 30);
        if (session.CameraAt(host, time) != null) throw new Exception("Phantom camera");
        long before = EditHistory.Position;
        try { session.CreateMulticam(host, [a, a], "Duplicate"); throw new Exception("Duplicate camera"); }
        catch (ArgumentException) { }
        var clip = session.CreateMulticam(host, [a, b], "机位");
        var state = session.CameraAt(host, time) ?? throw new Exception("Missing multicam");
        if (state.Clip != clip || state.Current != 0 || state.Angles.Count != 2 ||
            state.Rows * state.Columns < 2 || EditHistory.Position != before + 1)
            throw new Exception("Wrong camera state or history");
        static int Code(Task<DisplayFrame> render) =>
            (int)Math.Round(render.GetAwaiter().GetResult().Pixels.Span[0] * 1023);
        int Red(ulong id) => Code(session.RenderAsync(id, time, 64, 32));
        int left = Red(a), right = Red(b);
        if (left <= 0 || right <= 0 || left == right || Red(host) != left ||
            Code(session.RenderAngleAsync(state, state.Angles[0], time, 64, 32)) != left ||
            Code(session.RenderAngleAsync(state, state.Angles[1], time, 64, 32)) != right)
            throw new Exception("Wrong angle frames");
        session.SwitchAngle(host, time, 0, false);
        if (EditHistory.Position != before + 1) throw new Exception("Same-angle edit added history");
        foreach (int index in new[] { -1, 2 })
        {
            try { session.SwitchAngle(host, time, index, false); throw new Exception("Invalid angle"); }
            catch (ArgumentOutOfRangeException) { }
        }
        session.SwitchAngle(host, time, 1, false);
        if (session.CameraAt(host, time)?.Current != 1 || Red(host) != right)
            throw new Exception("Switch did not update program");
        EditHistory.Undo();
        if (session.CameraAt(host, time)?.Current != 0 || Red(host) != left) throw new Exception("Switch undo");
        session.SwitchAngle(host, time, 1, true);
        if (session.CameraAt(host, time)?.Current != 1 || session.CameraAt(host, new(0, 1))?.Current != 0 ||
            Red(host) != right || session.Tracks(host).Sum(t => t.Blocks.Count) != 2)
            throw new Exception("Multicam cut");
        EditHistory.Undo();
        if (session.Tracks(host).Sum(t => t.Blocks.Count) != 1 ||
            session.CameraAt(host, time)?.Current != 0 || Red(host) != left)
            throw new Exception("Cut undo");
        EditHistory.Redo();
        if (session.Tracks(host).Sum(t => t.Blocks.Count) != 2 ||
            session.CameraAt(host, time)?.Current != 1 ||
            session.CameraAt(host, new(0, 1))?.Current != 0 || Red(host) != right)
            throw new Exception("Cut redo");
        EditHistory.Undo();
        EditHistory.Undo();
        if (session.VideoSequences().Count != 1 || session.Tracks(host).Any(t => t.Blocks.Count > 0) ||
            EditHistory.Position != before) throw new Exception("Creation undo");
        EditHistory.Redo();
        if (session.CameraAt(host, time)?.Current != 0 || Red(host) != left) throw new Exception("Creation redo");
        using var restored = EditorSession.RestoreOve(session.CaptureOve());
        var program = restored.VideoSequences().Single(s => s.Name == "Program");
        if (restored.CameraAt(program.Id, time)?.Angles.Count != 2 ||
            Code(restored.RenderAsync(program.Id, time, 64, 32)) != left)
            throw new Exception("Restored multicam");
        EditHistory.Clear();
        Console.WriteLine($"PASS: multicam creation, cut, switch, undo/redo, restore and track codes {left}/{right}");
    }
}
