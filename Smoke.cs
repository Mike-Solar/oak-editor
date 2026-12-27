using System.Diagnostics;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Interactivity;
using Avalonia.Media.Imaging;
using Avalonia.Threading;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void Smoke(string file, string? aep)
    {
        var original = vm.Json;
        vm.Add(Demo.Shape(vm.NextId));
        var dialog = new VertexDialog(vm);
        dialog.Show(this);
        using (var shot = dialog.CaptureRenderedFrame())
        {
            if (dialog.FindControl<ListBox>("Points")?.ItemCount != 4)
                throw new Exception("Path binding failed");
        }
        dialog.Close();
        dialog.Paths[0].Vertices[0].X = "618";
        dialog.Commit();
        if (!vm.HasChanges)
            throw new Exception("Missing dirty state");
        if (!vm.Json.Contains("618"))
            throw new Exception("Vertex edit failed");
        vm.X = "42";
        vm.Apply();
        AddEffect(null, new RoutedEventArgs());
        if (vm.Stack.Count != 1)
            throw new Exception(vm.Status);
        var gamma = vm.Stack.Single().Inputs.Single();
        gamma.Value = "1.5";
        vm.SetInput(gamma);
        if (vm.Stack.Single().Inputs.Single().Value != "1.5")
            throw new Exception("Effect parameter edit failed");
        vm.History(true);
        vm.History(false);
        using (var edited = Editor.Player(vm.Json, vm.Bindings))
            edited.Render(0, 1, new byte[edited.PreviewBytes(2)], 2);
        while (vm.CanUndo)
            vm.History(true);
        if (vm.HasChanges || vm.Json != original)
            throw new Exception("Undo failed");
        using var preview = Editor.Player(vm.Json, vm.Bindings);
        var pixels = new byte[preview.FrameBytes];
        preview.Render(0, 1, pixels);
        var next = new byte[pixels.Length];
        preview.Render(2, 1, next);
        if (next.SequenceEqual(pixels))
            throw new Exception("No motion");
        vm.Open(System.Text.Encoding.UTF8.GetBytes(original), "Solstice", false);
        vm.Status = "Ready";
        vm.RenderRequested += Request;
        vm.Quality = 2;
        vm.Frame = 30;
        vm.Quality = 0;
        vm.Frame = 0;
        WaitForPreview();
        if (bitmap?.PixelSize.Width != vm.Width)
            throw new Exception("Stale preview after scrub");
        this.CaptureRenderedFrame()!.Save(file, PngBitmapEncoderOptions.Default);
        Console.WriteLine(vm.Backend);
        if (aep != null)
        {
            vm.Open(File.ReadAllBytes(aep), "Imported", true);
            for (int i = 0; i < vm.SceneNames.Length; i++)
                vm.SceneIndex = i;
            Console.WriteLine(vm.Status);
            Console.WriteLine(vm.ImportReport);
            WaitForPreview();
        }
    }

    // Imported scenes may reference unbound footage. Exercise the editor
    // without opening files referenced by project data or rendering placeholders.
    internal void CheckImports(string[] projects)
    {
        int scenes = 0, layers = 0;
        foreach (string path in projects)
        {
            vm.Open(File.ReadAllBytes(path), Path.GetFileName(path), true);
            Console.WriteLine($"{Path.GetFileName(path)} · {vm.Status}");
            for (int i = 0; i < vm.SceneNames.Length; i++)
            {
                vm.SceneIndex = i;
                scenes++;
                for (int n = 0; n < vm.Rows.Count; n++)
                {
                    vm.Selection = n;
                    layers++;
                    if (vm.IsVector)
                    {
                        var dialog = new VertexDialog(vm);
                        dialog.Close();
                    }
                }
                using var frame = this.CaptureRenderedFrame();
            }
        }
        Console.WriteLine($"{projects.Length} projects, {scenes} compositions, {layers} layers");
    }

    void WaitForPreview()
    {
        var timeout = Stopwatch.StartNew();
        while (busy && timeout.Elapsed.TotalSeconds < 60)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        if (busy || vm.HasError || Viewer.Source == null)
            throw new Exception("Preview failed: " + vm.Error);
    }
}
