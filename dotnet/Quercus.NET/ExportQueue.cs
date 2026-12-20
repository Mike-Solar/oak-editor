namespace Quercus;

// Enqueue only on the session's owner thread. Workers never need the dispatcher.
internal sealed class ExportQueue
{
    internal const int Limit = 8;
    private readonly Dictionary<string, Task> pending = new(OperatingSystem.IsWindows()
        ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
    private Task tail = Task.CompletedTask;

    internal Task Enqueue(string path, Func<Action> freeze)
    {
        foreach (string key in pending.Where(p => p.Value.IsCompleted).Select(p => p.Key).ToArray())
            pending.Remove(key);
        if (pending.ContainsKey(path)) throw new IOException("Output already queued");
        if (pending.Count >= Limit) throw new InvalidOperationException("Export queue full");
        var encode = freeze();
        var previous = tail;
        tail = Task.Run(async () =>
        {
            // Even a cancelled job must take its turn and release its snapshot.
            await previous.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
            encode();
        });
        pending.Add(path, tail);
        return tail;
    }
}
