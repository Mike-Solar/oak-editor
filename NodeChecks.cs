using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Text;
using System.Globalization;
using System.Diagnostics;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void CheckNodes(string file)
    {
        vm.SetComposition("Orbit", 640, 360, 4, 30, "New project");
        vm.Add(Demo.Title(vm.NextId, 640, 360));
        vm.Frame = 15;
        vm.ChannelIndex = 0;
        vm.SelectedChannel.Value = "60";
        vm.ChangeChannel(vm.SelectedChannel, false);
        vm.RenderRequested += Request;
        Request();
        WaitForPreview();
        var original = previewBuffer.ToArray();
        var cold = new List<double>();
        var warm = new List<double>();
        var probe = new byte[original.Length];
        for (int i = 0; i < 9; i++)
        {
            var sw = Stopwatch.StartNew();
            player!.Render(i, 30, probe, 1);
            cold.Add(sw.Elapsed.TotalMilliseconds);
            var snapshot = probe.ToArray();
            sw.Restart();
            player.Render(i, 30, probe, 1);
            warm.Add(sw.Elapsed.TotalMilliseconds);
            if (!probe.SequenceEqual(snapshot))
                throw new Exception("Cached preview differs");
        }
        Console.WriteLine($"{player!.Backend} 640x360 median across nine pairs, miss {cold.Order().ElementAt(4):0.000} ms, hit {warm.Order().ElementAt(4):0.000} ms");
        // Compare identical compiled snapshots, bindings, frame dimensions and
        // render calls. Alternate order to avoid always warming one path first.
        using var scene = Quercus.Composition.Load(Encoding.UTF8.GetBytes(vm.Json));
        byte[] files = vm.Bindings;
        var createTimes = new List<double>();
        var replaceTimes = new List<double>();
        var other = new byte[probe.Length];
        for (int i = 0; i < 9; i++)
        {
            void CreateAndRender()
            {
                var sw = Stopwatch.StartNew();
                using var fresh = scene.CreatePlayer(files);
                fresh.Render(i, 30, other);
                createTimes.Add(sw.Elapsed.TotalMilliseconds);
            }
            void ReplaceAndRender()
            {
                var sw = Stopwatch.StartNew();
                player.Replace(scene, files);
                player.Render(i, 30, probe);
                replaceTimes.Add(sw.Elapsed.TotalMilliseconds);
            }
            if (i % 2 == 0)
            {
                CreateAndRender();
                ReplaceAndRender();
            }
            else
            {
                ReplaceAndRender();
                CreateAndRender();
            }
            if (!probe.SequenceEqual(other))
                throw new Exception("Player replacement pixel mismatch");
        }
        Console.WriteLine($"Snapshot plus first render, nine pairs, median create {createTimes.Order().ElementAt(4):0.000} ms, replace {replaceTimes.Order().ElementAt(4):0.000} ms");
        var initial = player;
        var before = vm.Json;
        var dialog = new NodeDialog(vm);
        dialog.Show(this);
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            using var shot = dialog.CaptureRenderedFrame();
        }
        void Click(Control control)
        {
            Layout();
            var p = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), dialog)!.Value;
            dialog.MouseMove(p);
            dialog.MouseDown(p, MouseButton.Left);
            dialog.MouseUp(p, MouseButton.Left);
            Dispatcher.UIThread.RunJobs();
        }
        void Assert(bool ok, string stage)
        {
            if (!ok)
                throw new Exception(stage + " " + dialog.Problem.Text);
        }
        foreach (string bad in new[] { "value +", "sin(", "loop(-1)", "property(999, y)", "1e900", "alert(time)" })
        {
            dialog.Input.Text = bad;
            Click(dialog.BuildButton);
            Assert(!string.IsNullOrEmpty(dialog.Problem.Text) && vm.Json == before, "accepted " + bad);
        }
        dialog.Input.Text = "value + 2 * time";
        Click(dialog.BuildButton);
        Assert(dialog.Sample.Text == "= 61", "expression sample " + dialog.Sample.Text);
        var root = dialog.Board.Selected!;
        void Wire(Point a, Point b)
        {
            var p = dialog.Board.TranslatePoint(a, dialog)!.Value;
            var q = dialog.Board.TranslatePoint(b, dialog)!.Value;
            dialog.MouseMove(p);
            dialog.MouseDown(p, MouseButton.Left);
            dialog.MouseMove(q, RawInputModifiers.LeftMouseButton);
            dialog.MouseUp(q, MouseButton.Left);
            Layout();
        }
        Wire(root.Output, root.Inputs[1].Input(0));
        Assert(dialog.Problem.Text == L.T("Cyclic connection"), "cycle");
        Wire(root.Inputs[0].Output, root.Inputs[1].Input(0));
        Assert(dialog.Sample.Text == "= 90", "wire " + dialog.Sample.Text);
        dialog.Fragment.Text = "value + 28 * sin(time)";
        Click(dialog.ReplaceButton);
        Assert(dialog.Input.Text!.Contains("28"), "subtree");
        dialog.Input.Text = "property(1, x) + 36 * sin(time)";
        Click(dialog.BuildButton);
        Layout();
        dialog.CaptureRenderedFrame()!.Save(file, PngBitmapEncoderOptions.Default);
        Click(dialog.EffectsTab);
        dialog.Effects.SelectedIndex = 0;
        Click(dialog.AppendEffect);
        dialog.Effects.SelectedIndex = 1;
        Click(dialog.AppendEffect);
        Click(dialog.Earlier);
        Click(dialog.Bypass);
        dialog.Number.Text = "8";
        Click(dialog.SetParameter);
        Layout();
        dialog.CaptureRenderedFrame()!.Save(file + ".effects.png", PngBitmapEncoderOptions.Default);
        Click(dialog.Commit);
        WaitForPreview();
        Assert(vm.Stack.Count == 2 && !vm.Stack[0].Enabled && vm.Selected!["effects"]![0]!["type_id"]!.ToString().EndsWith("blur"), "stack");
        Assert(vm.Stack[0].Inputs.Single().Value == "8", "effect parameter");
        Assert(Math.Abs(double.Parse(vm.SelectedChannel.Value, CultureInfo.InvariantCulture) - 60 - 36 * Math.Sin(.5)) < .001, "engine evaluation");
        Assert(ReferenceEquals(initial, player) && !original.SequenceEqual(previewBuffer), "stale preview");
        var saved = Editor.ReadProject(Encoding.UTF8.GetBytes(vm.SerializeProject()));
        vm.History(true);
        WaitForPreview();
        Assert(vm.Json == before && previewBuffer.SequenceEqual(original), "undo preview");
        vm.Restore(saved, null, false);
        WaitForPreview();
        Assert(vm.Expression != null && vm.Stack.Count == 2, "restore");
        CacheChoice.SelectedIndex = 0;
        ResetPreview(null, new());
        WaitForPreview();
        Assert(previewBudget == 0 && initial == player, "cache reset");
        vm.Quality = 1;
        WaitForPreview();
        Assert(previewBuffer.Length == 320 * 180 * 4, "resolution");
        var playFrom = vm.Frame;
        Play(null, new());
        // DispatcherTimer requires a running event loop, not just queued jobs.
        using (var timeout = new CancellationTokenSource(TimeSpan.FromMilliseconds(450)))
            Dispatcher.UIThread.MainLoop(timeout.Token);
        vm.Playing = false;
        WaitForPreview();
        Assert(vm.Frame != playFrom, "playback stalled");
        Console.WriteLine("Formula validation, connections, effect order, bypass, GPU snapshot reuse, undo, save and cache reset passed");
    }
}
