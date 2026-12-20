using Oak.Application;
using Quercus;

internal sealed partial class Viewer
{
    // Render one frame ahead of the audio clock. Only Tick can publish it.
    // Each outstanding allocation has exactly one owner, even if Stop races
    // with completion on the render thread.
    private sealed record Upcoming(long Position, long Revision, CancellationTokenSource Cancel, Task<DisplayFrame> Work);
    private Upcoming? upcoming;

    private void DiscardUpcoming()
    {
        if (upcoming is not { } stale) return;
        upcoming = null;
        stale.Cancel.Cancel();
        _ = Retire(stale);

        static async Task Retire(Upcoming stale)
        {
            try { (await stale.Work.ConfigureAwait(false)).External?.Dispose(); }
            catch (Exception) { /* Superseded speculative render. Demand rendering reports failures. */ }
            finally { stale.Cancel.Dispose(); }
        }
    }

    private async Task<DisplayFrame> PlaybackFrame(ProjectDocument project, ulong id, Rational time, CancellationToken token)
    {
        if (upcoming is not { } next || next.Position != position || next.Revision != project.Revision)
        {
            DiscardUpcoming();
            return await project.RenderSharedAsync(id, time, width, height, token);
        }
        upcoming = null;
        using (next.Cancel)
        using (token.Register(next.Cancel.Cancel))
            return await next.Work;
    }

    private void QueueUpcoming(ProjectDocument project, ulong id)
    {
        if (position >= last || FrameTime.FirstSample(position + 1, rate) >= transport.PlaybackRange.EndSample ||
            HasCachedFrame(project, id, position + 1)) return;
        var cancel = new CancellationTokenSource();
        try
        {
            var time = new Rational(checked((position + 1) * rate.Denominator), rate.Numerator);
            upcoming = new(position + 1, project.Revision, cancel,
                project.RenderSharedAsync(id, time, width, height, cancel.Token));
        }
        catch (Exception) { cancel.Dispose(); }
    }
}
