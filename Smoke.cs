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
        vm.Open(System.Text.Encoding.UTF8.GetBytes(Demo.Project().ToJsonString()), "Solstice", false);
        var original = vm.Json;
        vm.Add(Demo.Shape(vm.NextId));
        Paths.IsVisible = true;
        using (var layout = this.CaptureRenderedFrame())
            Paths.Refresh();
        var center = new Avalonia.Point(Paths.Bounds.Width / 2, Paths.Bounds.Height / 2);
        var scale = Math.Min(Paths.Bounds.Width / 1280, Paths.Bounds.Height / 720);
        var tip = center - new Avalonia.Point(0, 160 * scale);
        if (!Paths.Begin(tip, 0))
            throw new Exception("Cannot grab vertex: " + vm.Status);
        Paths.Move(tip + new Avalonia.Point(20 * scale, 0));
        Paths.Commit();
        Paths.IsVisible = false;
        if (Math.Abs(vm.Selected!["source"]!["vector"]!["shapes"]![0]!["contours"]![0]!["keys"]![0]!["vertices"]![0]![0]!.GetValue<double>() - 660) > 0.001)
            throw new Exception("Incorrect vertex displacement");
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
        vm.AddMask();
        vm.Retime("Key", 0.5, 0);
        if (!vm.Rows[0].Keys.Contains(0.5))
            throw new Exception("Path keys did not move");
        vm.History(true);
        vm.History(true);
        vm.TransformRows[0].Value = "42";
        vm.ChangeChannel(vm.TransformRows[0], false);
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
        var inspector = new InspectorDialog(vm);
        inspector.Show(this);
        using (var shot = inspector.CaptureRenderedFrame())
            shot!.Save(file + ".inspector.png", PngBitmapEncoderOptions.Default);
        inspector.CheckEditing();
        inspector.Close();
        using (var sample = Editor.Player(vm.Json, vm.Bindings))
            sample.Render(1, 1, new byte[sample.PreviewBytes(2)], 2);
        while (vm.CanUndo)
            vm.History(true);
        if (vm.HasChanges || vm.Json != original)
            throw new Exception("Undo failed");
        using var preview = Editor.Player(vm.Json, vm.Bindings);
        var pixels = new byte[preview.FrameBytes];
        preview.Render(0, 1, pixels);
        var next = new byte[pixels.Length];
        preview.Render(2, 1, next);
        if (!ComparePixels(pixels, pixels, vm.Width, vm.Height).StartsWith("Exact") || ComparePixels(next, pixels, vm.Width, vm.Height).StartsWith("Exact"))
            throw new Exception("Reference comparison failed");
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
        vm.Selection = 1;
        Paths.IsVisible = true;
        Paths.Refresh();
        using (var shot = this.CaptureRenderedFrame())
            shot!.Save(file + ".paths.png", PngBitmapEncoderOptions.Default);
        Paths.IsVisible = false;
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
