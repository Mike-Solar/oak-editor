using System.Diagnostics;
using Quercus;

internal sealed partial class Workspace
{
    // Opt-in hardware run. Four 30p and two 60p inputs, no proxies or audio.
    // Count distinct compositor acknowledgements, independent of UI polling.
    internal async Task VerifyMultitrackPlayback()
    {
        string folder = Environment.GetEnvironmentVariable("OAK_INPUT_DIR") ?? throw new ArgumentException("OAK_INPUT_DIR");
        int tracks = int.Parse(Environment.GetEnvironmentVariable("TRACKS") ?? "4");
        if (tracks is not (2 or 4)) throw new ArgumentOutOfRangeException(nameof(tracks));
        int rate = 120 / tracks;
        var session = EditorSession.Create();
        var sources = Enumerable.Range(tracks == 4 ? 1 : 5, tracks)
            .Select(n => session.Import(Path.Combine(folder, n + ".mp4"))).ToArray();
        var seq = session.CreateSequence("Multitrack", 3840, 2160, new(rate, 1));
        for (int i = 0; i < tracks; i++)
        {
            if (i > 0) session.AddTrack(TrackMedia.Video);
            session.PlaceVideo(sources[i], (nuint)i, 0, rate * 30);
        }
        Begin(session);
        sequenceViewer.Load(document, seq, 3840, 2160, new(rate, 1), new(30, 1), false);
        await sequenceViewer.Pending;
        await sequenceViewer.VerifyRaster(3840, 2160, 0);
        await Task.Delay(1500);
        sequenceViewer.ClickPlay();
        await Task.Delay(1500);
        long start = sequenceViewer.Position;
        long count = sequenceViewer.PresentationCount;
        var elapsed = Stopwatch.StartNew();
        await Task.Delay(24000);
        elapsed.Stop();
        long frames = sequenceViewer.PresentationCount - count;
        long advanced = sequenceViewer.Position - start;
        Console.WriteLine(FormattableString.Invariant($"LIVE tracks={tracks} frames={frames} seconds={elapsed.Elapsed.TotalSeconds:F3} fps={frames / elapsed.Elapsed.TotalSeconds:F2} playhead={advanced}"));
        if (transport.Active != sequenceViewer || frames <= 0 || advanced <= 0) throw new Exception("Playback stalled");
        sequenceViewer.Pause();
        await sequenceViewer.Pending;
        await Task.Delay(300);
        if (!sequenceViewer.Displayed || sequenceViewer.NeedsCpuPreview) throw new Exception("Missing stopped frame");
        Close();
    }
}
