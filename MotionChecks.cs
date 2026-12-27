using System.Diagnostics;
using System.Text;
using System.Text.Json.Nodes;
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Quercus;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void CheckMotion(string file)
    {
        static void Assert(bool ok, string message)
        {
            if (!ok)
                throw new Exception(message);
        }
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            using var shot = this.CaptureRenderedFrame();
        }
        vm.SetComposition("Kinetics", 480, 270, 3, 24, "New project");
        vm.Add(Demo.Title(1, 480, 270));
        vm.Preset("rise");
        vm.MarkAll();
        Assert(vm.Marked.Count >= 4, "multi-property selection");
        vm.Batch("ease");
        vm.CopyKeys();
        vm.Batch("double");
        Assert(Math.Abs(Editor.Seconds(vm.KeysOf("opacity")![1]!["time"]!) - 1.2) < 0.001, "stretch");
        vm.Batch("half");
        vm.Batch("move", 0.1);
        vm.Frame = 24;
        vm.PasteKeys();
        Assert(vm.KeysOf("opacity")!.Count == 4, "batch paste");
        vm.MarkAll();
        var preset = vm.SaveMotion();
        vm.Batch("remove");
        Assert(vm.KeysOf("y")!.Count == 0, "batch delete");
        vm.Frame = 0;
        vm.LoadMotion(preset);
        vm.ChannelIndex = 1;
        vm.SetSpeed(0, "outgoing", 0.2, 12);
        using (var scene = Composition.Load(Encoding.UTF8.GetBytes(vm.Json)))
        {
            var props = JsonNode.Parse(scene.Velocities(1, 10000))![0]!;
            Assert(Math.Abs(Editor.Scalar(props!["y"]) - 12) < 1, "speed handle");
        }
        vm.Frame = 3;
        vm.SetRange("begin");
        vm.SetRange("mark");
        vm.SetRange("layerMark");
        vm.Frame = 30;
        vm.SetRange("end");
        Assert(vm.LoopStart == 3 && vm.LoopEnd == 31, "work area");
        vm.MovePosition(0, new Point(48, 60), new Point(48, 60), "key");
        vm.MovePosition(0.6, new Point(300, 40), new Point(48, 40), "key");
        vm.MovePosition(0, new Point(120, 180), new Point(48, 60), "outgoing");
        vm.Preset("reveal");
        vm.Frame = 12;
        vm.Edit(layers =>
        {
            var l = layers[0]!;
            l["shutter"] = Demo.Object(new
            {
                seconds = 0.03,
                samples = 4
            });
            l["effects"] = JsonNode.Parse("""[{"type_id":"org.olivevideoeditor.Olive.gamma","params":{"gamma_in":1},"curves":{"gamma_in":[{"time":[0,1],"value":1},{"time":[1,1],"value":1.5}]}}]""");
        });
        vm.Add(Demo.Object(new
        {
            id = 2,
            source = "adjustment",
            curves = new
            {
                exposure = new[] { new { time = new[] { 0, 1 }, value = 1 } }
            }
        }));
        vm.Selection = 1;
        var saved = Editor.ReadProject(Encoding.UTF8.GetBytes(vm.SerializeProject()));
        vm.Restore(saved, null, false);
        vm.Selection = 1;
        Assert(vm.LoopStart == 3 && vm.Markers().Count() == 1 && vm.Markers(vm.Selected).Count() == 1, "marker roundtrip");
        vm.ChannelIndex = 1;
        vm.Graph = true;
        Curves.Speed = true;
        Paths.Motion = true;
        Paths.IsVisible = true;
        Request();
        WaitForPreview();
        Layout();
        Paths.Refresh();
        Layout();
        this.CaptureRenderedFrame()!.Save(file, PngBitmapEncoderOptions.Default);
        Assert(previewBuffer.Any(v => v != 0), "empty motion preview");
        Console.WriteLine("Motion keys, curve velocities, markers, title, adjustment, shutter, preset and reload passed");
        var folder = Directory.CreateTempSubdirectory("oak-effects-motion-");
        string? old = Environment.GetEnvironmentVariable("OAK_EFFECTS_CACHE_DIR");
        try
        {
            int CacheCount() => old == null || !Directory.Exists(old) ? 0 : Directory.GetFiles(old, "*.cache", SearchOption.AllDirectories).Length;
            int before = CacheCount();
            using (var scene = Composition.Load(Encoding.UTF8.GetBytes(vm.Json)))
            using (var renderer = scene.CreatePlayer(vm.Bindings, CompositionPlayer.DiskCacheFlag))
            {
                var a = new byte[renderer.FrameBytes];
                var b = new byte[a.Length];
                renderer.Render(12, 24, a);
                renderer.Render(12, 24, b);
                Assert(a.SequenceEqual(b) && (old == null || CacheCount() == before + 1), "disk cache");
                renderer.Replace(scene, vm.Bindings, 0);
                Assert(CacheCount() == before, "stale disk frames");
            }
            vm.SetComposition("Queue", 160, 90, 1, 12, "New project");
            vm.Add(Demo.Title(1, 160, 90));
            string PathFor(int i) => Path.Combine(folder.FullName, $"{i}.mp4");
            var first = EnqueueRender(PathFor(1));
            var cancel = EnqueueRender(PathFor(2));
            jobs[^1].Cancel!.Cancel();
            var third = EnqueueRender(PathFor(3));
            var all = Task.WhenAll(first, cancel, third);
            var sw = Stopwatch.StartNew();
            while (!all.IsCompleted && sw.Elapsed.TotalSeconds < 60)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(5);
            }
            Assert(all.IsCompletedSuccessfully && File.Exists(PathFor(1)) && !File.Exists(PathFor(2)) && File.Exists(PathFor(3)), string.Join(" | ", jobs.Select(j => j.State)));
            Console.WriteLine("Disk reuse, snapshot invalidation, queued export cancellation and continuation passed");
        }
        finally { folder.Delete(true); }
    }
}
