using Avalonia.Interactivity;
using Quercus;

namespace OakEffects;

public sealed partial class MainWindow
{
    readonly ExportQueue queue = new();
    sealed class Job(string path)
    {
        public readonly string Path = path;
        public CancellationTokenSource? Cancel = new();
        public string State = L.T("Queued");
    }
    readonly List<Job> jobs = [];
    void UpdateQueue()
    {
        int index = QueueList.SelectedIndex;
        QueueList.ItemsSource = jobs.Select(j => $"{j.State}   {j.Path}").ToArray();
        QueueList.SelectedIndex = index;
        int selected = DeliveryList.SelectedIndex;
        DeliveryList.ItemsSource = QueueList.ItemsSource;
        DeliveryList.SelectedIndex = selected;
    }
    void CancelJob(object? s, RoutedEventArgs e)
    {
        if ((s is Avalonia.Controls.Button { Tag: "delivery" } ? DeliveryList.SelectedIndex : QueueList.SelectedIndex) is int i && i >= 0 && i < jobs.Count)
            jobs[i].Cancel?.Cancel();
    }
    void CancelJobs(object? s, RoutedEventArgs e)
    {
        foreach (var job in jobs)
            job.Cancel?.Cancel();
    }
    async void Export(object? s, RoutedEventArgs e)
    {
        try
        {
            if (await Destination("mp4") is { } path)
                await EnqueueRender(path);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
    internal async Task EnqueueRender(string path)
    {
        while (jobs.Count >= 32 && jobs.FindIndex(j => j.Cancel == null) is int i && i >= 0)
            jobs.RemoveAt(i);
        var job = new Job(Path.GetFullPath(path));
        using var cancel = job.Cancel!;
        var token = cancel.Token;
        var progress = new Progress<double>(p =>
        {
            if (job.Cancel == null)
                return;
            vm.Status = job.State = L.Format("Exporting {0:P0}", p);
            UpdateQueue();
        });
        var work = queue.Enqueue(job.Path, () =>
        {
            var json = vm.Json;
            var files = vm.Bindings;
            int rate = (int)Math.Round(vm.Fps * 1000);
            return () =>
            {
                token.ThrowIfCancellationRequested();
                using var renderer = Editor.Player(json, files, 0);
                renderer.ExportVideo(job.Path, rate, 1000, token, progress);
            };
        }, cancel: token);
        jobs.Add(job);
        UpdateQueue();
        try
        {
            await work;
            job.State = "✓";
            vm.Status = L.Format("Exported {0}", job.Path);
        }
        catch (OperationCanceledException) { vm.Status = job.State = L.T("Export cancelled"); }
        catch (Exception ex) { vm.Status = job.State = ex.Message; }
        finally { job.Cancel = null; UpdateQueue(); }
    }
}
