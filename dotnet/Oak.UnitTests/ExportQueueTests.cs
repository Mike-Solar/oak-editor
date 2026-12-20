using Quercus;
using Xunit;

public sealed class ExportQueueTests
{
    [Fact]
    public async Task FreezesImmediatelyAndRunsInOrderDespiteFailureAndCancellation()
    {
        var queue = new ExportQueue();
        using var gate = new ManualResetEventSlim();
        using var stop = new CancellationTokenSource();
        var log = new List<int>();
        int value = 12;
        var first = queue.Enqueue("a", () => () =>
        {
            if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            log.Add(1);
            throw new IOException();
        });
        var second = queue.Enqueue("b", () => () =>
        {
            log.Add(2);
            stop.Token.ThrowIfCancellationRequested();
        });
        var last = queue.Enqueue("c", () =>
        {
            int snapshot = value;
            return () => log.Add(snapshot);
        });
        value = 33;
        stop.Cancel();
        gate.Set();
        await Assert.ThrowsAsync<IOException>(() => first);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);
        await last;
        Assert.True(second.IsCanceled);
        Assert.Equal([1, 2, 12], log);
        await queue.Enqueue("b", () => () => log.Add(4));
        Assert.Equal(4, log.Last());
    }

    [Fact]
    public async Task ReservesPathsAndLimitsSnapshots()
    {
        var queue = new ExportQueue();
        using var gate = new ManualResetEventSlim();
        int frozen = 0;
        Action Freeze()
        {
            frozen++;
            return () =>
            {
                if (!gate.Wait(TimeSpan.FromSeconds(10))) throw new TimeoutException();
            };
        }
        var jobs = new List<Task>();
        try
        {
            await Assert.ThrowsAsync<FormatException>(() => queue.Enqueue("0", () => throw new FormatException()));
            jobs.Add(queue.Enqueue("0", Freeze));
            await Assert.ThrowsAsync<IOException>(() => queue.Enqueue("0", Freeze));
            for (int i = 1; i < ExportQueue.Limit; i++) jobs.Add(queue.Enqueue(i.ToString(), Freeze));
            await Assert.ThrowsAsync<InvalidOperationException>(() => queue.Enqueue("excess", Freeze));
            Assert.Equal(ExportQueue.Limit, frozen);
        }
        finally { gate.Set(); }
        await Task.WhenAll(jobs);
        await queue.Enqueue("excess", Freeze);
    }
}
