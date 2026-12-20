using Oak.Application;
using Quercus;
using System.Runtime.InteropServices;

internal sealed partial class Viewer
{
    // A single contiguous region of the current sequence. Store the native
    // float pixels unchanged, including the transfer flag for mixed SDR/HDR.
    private sealed class Region(string directory, long revision, long first, int w, int h) : IDisposable
    {
        private readonly FileStream file = new(Path.Combine(directory, $"{Guid.NewGuid():N}.frames"),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        private readonly List<bool> pq = [];
        internal long Revision => revision;
        internal int Count => pq.Count;
        private readonly int stride = checked(w * h * 4 * sizeof(float));

        internal async Task Append(DisplayFrame frame, CancellationToken cancel)
        {
            if (frame.Width != w || frame.Height != h || frame.Pixels.Length * sizeof(float) != stride)
                throw new InvalidDataException("Unexpected preview dimensions");
            long offset = (long)Count * stride;
            try
            {
                // Only publish the index on the dispatcher once all bytes are on disk.
                await Task.Run(() =>
                {
                    if (SequenceStorage.Available(directory) < SequenceStorage.Reserve + stride)
                        throw new IOException("Insufficient space for the sequence cache");
                    RandomAccess.Write(file.SafeFileHandle, MemoryMarshal.AsBytes(frame.Pixels.Span), offset);
                }, cancel);
            }
            catch (ObjectDisposedException) { throw new OperationCanceledException(); }
            cancel.ThrowIfCancellationRequested();
            pq.Add(frame.IsPq);
        }

        internal Task<DisplayFrame>? Read(long frame, CancellationToken cancel)
        {
            long index = frame - first;
            if (index < 0 || index >= Count) return null;
            bool transfer = pq[(int)index];
            return Task.Run(() =>
            {
                var pixels = new float[stride / sizeof(float)];
                var bytes = MemoryMarshal.AsBytes(pixels.AsSpan());
                long offset = index * stride;
                while (!bytes.IsEmpty)
                {
                    cancel.ThrowIfCancellationRequested();
                    int read = RandomAccess.Read(file.SafeFileHandle, bytes, offset);
                    if (read == 0) throw new EndOfStreamException();
                    bytes = bytes[read..];
                    offset += read;
                }
                return new DisplayFrame(w, h, transfer, pixels);
            }, cancel);
        }

        public void Dispose() => file.Dispose();
    }

    private Region? region;
    internal int CachedFrames => region?.Count ?? 0;
    internal long CacheHits { get; private set; }

    internal void DropRegion()
    {
        var previous = region;
        region = null;
        previous?.Dispose();
    }

    private async Task<DisplayFrame> Preview(ProjectDocument project, ulong id, Rational time, CancellationToken cancel, float[]? buffer)
    {
        if (region != null && region.Revision != project.Revision) DropRegion();
        if (region is { } source && source.Read(position, cancel) is { } read)
        {
            try
            {
                var result = await read;
                cancel.ThrowIfCancellationRequested();
                if (source.Revision != project.Revision || region != source)
                    return await project.RenderAsync(id, time, width, height, cancel);
                CacheHits++;
                return result;
            }
            catch (Exception e) when (e is IOException or ObjectDisposedException)
            {
                cancel.ThrowIfCancellationRequested();
                report(e.Message);
            }
        }
        return buffer == null
            ? await project.RenderAsync(id, time, width, height, cancel)
            : await project.RenderIntoAsync(id, time, width, height, buffer, cancel);
    }

    internal long CacheBytes(long frames) => SequenceStorage.Bytes(frames, width, height);

    internal async Task CacheFrames(long start, long end, Action<long> progress, CancellationToken cancel)
    {
        if (document is not { } project || Id is not ulong id || !hasVideo ||
            start < 0 || start >= end || end > last + 1) throw new InvalidOperationException(Labels.NoData);
        var directory = project.CacheDirectory(() => Path.Combine(App.Defaults.CacheDirectory, "sequence"));
        Directory.CreateDirectory(directory);
        long bytes = SequenceStorage.Bytes(end - start, width, height);
        long free = SequenceStorage.Available(directory);
        if (!SequenceStorage.Fits(bytes, free))
            throw new IOException($"{Labels.Translate("menu.sequence.cache", "Cache sequence")}   {bytes / 1048576:N0} MiB > {Math.Max(0, free - SequenceStorage.Reserve) / 1048576:N0} MiB");
        var current = new Region(directory, project.Revision, start, width, height);
        DropRegion();
        region = current;
        for (long i = start; i < end; i++)
        {
            cancel.ThrowIfCancellationRequested();
            if (region != current || project.Revision != current.Revision) throw new OperationCanceledException();
            var time = new Rational(checked(i * rate.Denominator), rate.Numerator);
            var frame = await project.RenderAsync(id, time, width, height, cancel);
            cancel.ThrowIfCancellationRequested();
            if (region != current || project.Revision != current.Revision) throw new OperationCanceledException();
            await current.Append(frame, cancel);
            if (region != current || project.Revision != current.Revision) throw new OperationCanceledException();
            progress(i + 1 - start);
        }
    }
}

internal sealed partial class Workspace
{
    private CancellationTokenSource? caching;

    private void ClearCache()
    {
        caching?.Cancel();
        sequenceViewer.DropRegion();
        status.Text = Local("已清除序列缓存", "Sequence cache cleared");
    }

    private async Task CacheSequence(bool marked)
    {
        if (caching != null) { caching.Cancel(); return; }
        using var cancel = new CancellationTokenSource();
        caching = cancel;
        try
        {
            EnsureApplied();
            var seq = ActiveSequence;
            long start = 0, end = FrameTime.Count(document.Length(seq.Id), seq.FrameRate);
            if (marked)
            {
                var range = document.WorkArea(seq.Id) ?? throw new InvalidOperationException(Local("请先设置入出点", "Mark a range first"));
                start = FrameTime.Count(range.Start, seq.FrameRate);
                end = Math.Min(end, FrameTime.Count(range.End, seq.FrameRate));
            }
            if (end <= start || sequenceViewer.Id != seq.Id) throw new InvalidOperationException(Labels.NoData);
            long bytes = sequenceViewer.CacheBytes(end - start);
            if (bytes > 4L << 30)
            {
                var revision = document.Revision;
                var prompt = new Avalonia.Controls.Window { Title = Local("序列缓存", "Sequence cache"),
                    SizeToContent = Avalonia.Controls.SizeToContent.WidthAndHeight,
                    WindowStartupLocation = Avalonia.Controls.WindowStartupLocation.CenterOwner };
                var no = ActionButton(Local("取消", "Cancel"), () => prompt.Close(false));
                no.IsCancel = no.IsDefault = true;
                prompt.Content = new Avalonia.Controls.StackPanel { Margin = new Avalonia.Thickness(16), Spacing = 8, Children = {
                    new Avalonia.Controls.TextBlock { Text = Local("所需空间", "Space required") + $"   {bytes / 1073741824d:F2} GiB" },
                    Row(no, ActionButton(Local("继续", "Continue"), () => prompt.Close(true))) } };
                if (!await prompt.ShowDialog<bool>(this) || windowClosed || document.Revision != revision ||
                    sequenceViewer.Id != seq.Id) return;
            }
            transport.Stop();
            sequenceViewer.EndOverlay();
            string label = Local("序列缓存", "Sequence cache");
            await sequenceViewer.CacheFrames(start, end, n => status.Text = $"{label}   {n}/{end - start}   Esc", cancel.Token);
            status.Text = $"{label}   {end - start}";
        }
        catch (OperationCanceledException) { if (!windowClosed) status.Text = Labels.Cancelled; }
        catch (Exception error) { status.Text = error.Message; }
        finally { caching = null; }
    }
}
