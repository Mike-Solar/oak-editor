using System.Diagnostics;
using Oak.Application;
using Quercus;

/// <summary>One transport per window. All state changes resume on Avalonia's dispatcher.</summary>
internal sealed class PreviewTransport : IDisposable
{
    internal long ClockFrame { get; private set; }
    internal long ClockSample { get; private set; }
    internal long Queued => output?.QueuedFrames ?? 0;
    public Viewer? Active { get; private set; }
    private CancellationTokenSource? current;
    private AudioOutput? output;
    internal Task Completion { get; private set; } = Task.CompletedTask;

    public void Start(Viewer viewer, ProjectDocument document, ulong id, long frame, Rational rate,
        long end, bool audio, Action<string> report, long? resumeSample = null)
    {
        Stop();
        ClockSample = resumeSample ?? FrameTime.FirstSample(frame, rate);
        ClockFrame = frame;
        Active = viewer;
        viewer.Playing(true);
        current = new();
        Completion = Run(viewer, document, id, ClockSample, rate, end, audio, current, report);
    }

    public void Stop(Viewer? viewer = null)
    {
        if (Active == null || (viewer != null && viewer != Active)) return;
        Active.Playing(false);
        Active = null;
        var previous = current;
        current = null;
        previous?.Cancel();
        try { output?.Stop(); }
        catch (IOException error) { Console.Error.WriteLine(error.Message); }
    }

    private async Task Run(Viewer viewer, ProjectDocument document, ulong id, long start, Rational rate,
        long end, bool audio, CancellationTokenSource run, Action<string> report)
    {
        var token = run.Token;
        Task<float[]>? pending = null;
        try
        {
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
                if (sample >= end) break;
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
            viewer.Tick(long.MaxValue);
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
    }

    public void Dispose()
    {
        try { Stop(); }
        finally { output?.Dispose(); }
    }
}
