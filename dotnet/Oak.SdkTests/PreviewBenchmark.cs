using System.Diagnostics;
using Oak.Application;
using Quercus;

/// <summary>Unpaced, single-video-track throughput. Includes the managed
/// handoff. Excludes the compositor, audio clock and presentation.</summary>
internal static class PreviewBenchmark
{
    public static void Run(string path)
    {
        const int warmup = 8, samples = 48, block = warmup + samples;
        using var session = EditorSession.Create();
        ulong media = session.Import(Path.GetFullPath(path));
        var source = session.MediaItems().Single();
        if (source.Width <= 0 || source.Height <= 0 || FrameTime.Count(source.Length, source.Rate) < block * 2 + 4)
            throw new ArgumentException("Provide a video with at least 116 frames.");
        var viewer = session.CreateSequence("Benchmark", source.Width, source.Height, source.Rate);
        session.PlaceVideo(media, 0, 0, block * 2 + 4);
        foreach (int divisor in new[] { 1, 2 })
        {
            var (w, h) = PreviewSurface.Size(source.Width, source.Height, divisor);
            int length = checked(w * h * 4);
            var buffers = new[] { new float[length], new float[length] };
            var ms = new double[samples];
            double signal = 0;
            for (int i = 0; i < block; i++)
            {
                int index = i + (divisor - 1) * (block + 4);
                var time = new Rational(checked(index * source.Rate.Denominator), source.Rate.Numerator);
                var destination = buffers[i % 2];
                long start = Stopwatch.GetTimestamp();
                var frame = session.RenderIntoAsync(viewer, time, w, h, destination).GetAwaiter().GetResult();
                if (i >= warmup) ms[i - warmup] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                if (!frame.Pixels.Equals(new ReadOnlyMemory<float>(destination)))
                    throw new InvalidOperationException("Renderer ignored output buffer");
                signal += frame.Pixels.Span[length / 2];
            }
            Array.Sort(ms);
            Console.WriteLine(FormattableString.Invariant(
                $"{w}x{h} samples={samples} fps={1000 / ms.Average():F2} median_ms={(ms[23]+ms[24])/2:F2} p95_ms={ms[45]:F2} signal={signal:R}"));
        }
    }
}
