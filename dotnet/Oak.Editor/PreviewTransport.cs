using System.Diagnostics;
using Oak.Application;
using Quercus;

/// <summary>One transport per window. All state changes resume on Avalonia's dispatcher.</summary>
internal sealed class PreviewTransport : IDisposable
{
    internal event Action<StereoPeaks>? LevelsChanged;
    internal readonly record struct Bounds(long LoopFrame, long EndSample);
    internal Bounds PlaybackRange { get; private set; }
    internal long ClockFrame { get; private set; }
    internal long ClockSample { get; private set; }
    internal long Queued => output?.QueuedFrames ?? 0;
    public Viewer? Active { get; private set; }
    private CancellationTokenSource? current;
    private AudioOutput? output;
    internal Task Completion { get; private set; } = Task.CompletedTask;

    public void Start(Viewer viewer, ProjectDocument document, ulong id, long frame, Rational rate,
        long end, bool audio, Action<string> report, long? resumeSample = null, long loopFrame = 0)
    {
        Stop();
        ClockSample = resumeSample ?? FrameTime.FirstSample(frame, rate);
        PlaybackRange = new(loopFrame, end);
        ClockFrame = frame;
        Active = viewer;
        viewer.Playing(true);
        current = new();
        Completion = Run(viewer, document, id, ClockSample, rate, end, audio, current, report, loopFrame);
    }

    public void Stop(Viewer? viewer = null)
    {
        if (Active == null || (viewer != null && viewer != Active)) return;
        Active.Playing(false);
        Active = null;
        LevelsChanged?.Invoke(StereoPeaks.Silence);
        var previous = current;
        current = null;
        previous?.Cancel();
        try { output?.Stop(); }
        catch (IOException error) { Console.Error.WriteLine(error.Message); }
    }

    private async Task Run(Viewer viewer, ProjectDocument document, ulong id, long start, Rational rate,
        long end, bool audio, CancellationTokenSource run, Action<string> report, long loopFrame)
    {
        var token = run.Token;
        Task<float[]>? pending = null;
        try
        {
            long finalFrame = checked((long)((Int128)(end - 1) * rate.Numerator / ((Int128)48000 * rate.Denominator)));
            while (start < end)
            {
                await PlayOnce(start, finalFrame);
                if (!viewer.LoopPlayback || token.IsCancellationRequested) break;
                start = FrameTime.FirstSample(loopFrame, rate);
                ClockSample = start;
                ClockFrame = loopFrame;
                await viewer.Pending;
                token.ThrowIfCancellationRequested();
                viewer.Tick(loopFrame);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error) { if (!token.IsCancellationRequested) report(error.Message); }
        finally
        {
            if (current == run) Stop();
            if (pending != null)
            {
                try { await pending; }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception error) { Console.Error.WriteLine(error.Message); }
            }
            run.Dispose();
        }

        async Task PlayOnce(long start, long finalFrame)
        {
            var levels = new PlaybackLevels();
            long cursor = start;
            if (cursor >= end) return;
            await viewer.Pending;
            token.ThrowIfCancellationRequested();
            if (audio)
            {
                output ??= new AudioOutput();
                int first = (int)Math.Min(24000, end - cursor);
                var block = await document.MixAsync(id, cursor, first, token);
                token.ThrowIfCancellationRequested();
                output.Stop();
                output.Push(block);
                levels.Append(cursor, block);
                // Ignore silence from the idle stream before this first push.
                output.TakeUnderrunFrames();
                cursor += first;
            }
            var elapsed = Stopwatch.StartNew();
            long lastSample = -1;
            var progress = Stopwatch.StartNew();
            while (true)
            {
                token.ThrowIfCancellationRequested();
                if (audio && cursor < end && output!.TakeUnderrunFrames() > 0)
                    throw new IOException("Audio buffer underrun");
                long sample = audio ? cursor - output!.QueuedFrames :
                    start + (long)(elapsed.Elapsed.TotalSeconds * 48000);
                if (sample != lastSample) progress.Restart();
                if (progress.Elapsed.TotalSeconds > 2) throw new IOException("Audio output stalled");
                lastSample = sample;
                var peaks = levels.Consume(sample);
                if (peaks.HasValue) LevelsChanged?.Invoke(peaks.Value);
                if (sample >= end)
                {
                    // Keep the final partial window visible through a display refresh.
                    if (peaks.HasValue)
                    {
                        ClockSample = end - 1;
                        ClockFrame = checked((long)((Int128)(end - 1) * rate.Numerator / ((Int128)48000 * rate.Denominator)));
                        viewer.Tick(finalFrame);
                        await Task.Delay(40, token);
                    }
                    break;
                }
                long target = checked((long)((Int128)sample * rate.Numerator / ((Int128)48000 * rate.Denominator)));
                if (audio && cursor < end && cursor - sample < 24000)
                {
                    int count = (int)Math.Min(9600, end - cursor);
                    // Prefetch exactly one block without blocking video ticks.
                    pending ??= document.MixAsync(id, cursor, count, token);
                    if (pending.IsCompleted)
                    {
                        var ready = pending;
                        pending = null;
                        var block = await ready;
                        token.ThrowIfCancellationRequested();
                        output!.Push(block);
                        levels.Append(cursor, block);
                        if (output.TakeUnderrunFrames() > 0)
                            throw new IOException("Audio buffer underrun");
                        cursor += count;
                    }
                }
                ClockSample = sample;
                ClockFrame = target;
                viewer.Tick(target);
                await Task.Delay(4, token);
            }
            await viewer.Pending;
            token.ThrowIfCancellationRequested();
            viewer.Tick(finalFrame);
        }
    }

    public void Dispose()
    {
        try { Stop(); }
        finally { output?.Dispose(); }
    }
}
