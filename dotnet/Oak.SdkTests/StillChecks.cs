using Oak.Application;
using Quercus;

internal static class StillChecks
{
    internal static void Run(string file)
    {
        var session = EditorSession.Create();
        using var doc = new ProjectDocument(session, Path.GetDirectoryName(file)!);
        var seq = doc.CreateFromMedia(true, [], [file], null);
        var image = doc.Sources.Single();
        var fps = doc.Sequences.Single(s => s.Id == seq).FrameRate;
        var clip = doc.Tracks(seq).SelectMany(t => t.Blocks).Single(t => t.IsClip);
        if (FrameTime.Count(image.Length, fps) != 125 || FrameTime.Count(clip.End, fps) != 125)
            throw new Exception("Expected five seconds at the fixture's nominal 25 fps");
        bool alpha = Path.GetFileName(file) == "alpha.png";
        void Red(ulong id, int frame)
        {
            var rgb = session.RenderAsync(id, new(frame, 25), 128, 72).GetAwaiter().GetResult().Pixels.Span;
            if (Math.Abs(rgb[3] - (alpha ? .5 : 1)) > .02 || rgb[0] < (alpha ? .65 : .85) || rgb[1] > .15 || rgb[2] > .15) throw new Exception($"Wrong still frame {file} {frame}: {rgb[0]}");
        }
        Red(image.Id, 0);
        Red(seq, 124);
        Red(seq, 1);
        Red(image.Id, 119);
        doc.Move(doc.PlanMove(seq, [clip.Id]), 25);
        doc.Trim(session.PlanTrim(seq, clip.Id, true), 0);
        doc.Trim(session.PlanTrim(seq, clip.Id, false), 180);
        Red(seq, 0);
        Red(seq, 179);
        doc.Trim(session.PlanTrim(seq, clip.Id, true), 7);
        doc.Trim(session.PlanTrim(seq, clip.Id, false), 40);
        Red(seq, 39);
        Red(seq, 7);
        if (alpha) { Console.WriteLine("STILL_ALPHA_OK"); return; }
        var output = file + ".mp4";
        if (File.Exists(output)) throw new IOException("Output already exists");
        session.ExportAsync(seq, output, ExportPreset.H264, false).GetAwaiter().GetResult();
        Console.WriteLine("STILL_OK " + Path.GetExtension(file));
    }
}
