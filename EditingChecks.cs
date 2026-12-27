using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using System.Globalization;
using System.Text;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void CheckEditing(string screenshot)
    {
        void Layout()
        {
            Dispatcher.UIThread.RunJobs();
            using var shot = this.CaptureRenderedFrame();
        }
        void Click(Control control)
        {
            Layout();
            var point = control.TranslatePoint(new Point(control.Bounds.Width / 2, control.Bounds.Height / 2), this)!.Value;
            this.MouseMove(point);
            this.MouseDown(point, MouseButton.Left);
            this.MouseUp(point, MouseButton.Left);
            Layout();
        }
        void Set(int channel, int frame, string value)
        {
            vm.Frame = frame;
            vm.ChannelIndex = channel;
            Layout();
            LaneValue.Text = value;
            Click(LaneSet);
            if (!vm.OnKey || Math.Abs(double.Parse(vm.SelectedChannel.Value, CultureInfo.InvariantCulture) - double.Parse(value, CultureInfo.InvariantCulture)) > 0.0001)
                throw new Exception($"Set failed {channel}/{frame}: {vm.Status}, {vm.SelectedChannel.Value}");
        }
        byte[] Render()
        {
            using var p = Editor.Player(vm.Json, vm.Bindings);
            var pixels = new byte[p.FrameBytes];
            p.Render(vm.Frame, 30, pixels);
            return pixels;
        }
        if (vm.HasLayer)
            throw new Exception("Expected an empty startup");
        vm.SetComposition("Motion 01", 960, 540, 5, 30, "New project");
        Click(InsertText);
        if (!vm.IsText)
            throw new Exception("Text tool failed");
        TextContent.Text = "OAK EFFECTS\n动效设计";
        vm.Family = "Noto Sans CJK SC";
        vm.FontSizeText = "52";
        vm.Hex = "#E4C7FFFF";
        Click(TextApply);
        if (!vm.Caption.Contains("动效设计"))
            throw new Exception("Caption not committed");
        var original = Render();
        if (!original.Any(v => v != 0))
            throw new Exception("No glyph pixels");
        Set(0, 0, "100");
        Set(0, 60, "340");
        Set(1, 0, "120");
        Set(1, 60, "240");
        vm.Frame = 30;
        if (vm.TransformRows[0].Value != "220" || vm.TransformRows[1].Value != "180")
            throw new Exception("Incorrect interpolation");
        vm.Frame = 0;
        vm.ChannelIndex = 0;
        vm.Interpolation(1);
        vm.Frame = 30;
        if (vm.SelectedChannel.Value != "100")
            throw new Exception("Hold failed");
        vm.Frame = 0;
        vm.Interpolation(2);
        vm.Frame = 60;
        vm.Interpolation(2);
        vm.Frame = 30;
        if (Math.Abs(double.Parse(vm.SelectedChannel.Value, CultureInfo.InvariantCulture) - 220) > 0.001)
            throw new Exception("Bezier failed: " + vm.SelectedChannel.Value);
        Layout();
        double span = Tracks.Bounds.Width - 236;
        var key = Tracks.TranslatePoint(new Point(218 + span * 2 / 5, 78), this)!.Value;
        var dest = key + new Point(span / 5, 0);
        this.MouseMove(key);
        this.MouseDown(key, MouseButton.Left);
        this.MouseMove(dest, RawInputModifiers.LeftMouseButton);
        this.MouseUp(dest, MouseButton.Left);
        Layout();
        if (Editor.Seconds(vm.KeysOf("x")![1]!["time"]!) != 3 || Editor.Seconds(vm.KeysOf("y")![1]!["time"]!) != 2)
            throw new Exception("Drag changed the wrong channel: " + vm.Status);
        vm.History(true);
        vm.History(false);
        vm.ChannelIndex = 0;
        vm.Frame = 0;
        vm.JumpKey(1);
        if (vm.Frame != 90)
            throw new Exception("Key navigation failed");
        vm.CopyKey();
        vm.Frame = 120;
        vm.PasteKey();
        if (!vm.OnKey || vm.ModeIndex != 2 || vm.KeysOf("x")!.Count != 3)
            throw new Exception("Copy lost the key or its interpolation");
        vm.History(true);
        vm.Frame = 90;
        vm.ChangeChannel(vm.SelectedChannel, true);
        if (vm.OnKey)
            throw new Exception("Remove key failed");
        vm.History(true);
        vm.Frame = 30;
        var pixels = Render();
        foreach (var (id, v) in new[] { (9, "-1"), (10, "0"), (11, "4") })
        {
            Set(id, 30, v);
            var adjusted = Render();
            if (pixels.SequenceEqual(adjusted))
                throw new Exception("No pixel change: " + id);
            pixels = adjusted;
        }
        Set(9, 60, "0");
        Set(10, 60, "100");
        Set(11, 60, "0");
        pixels = Render();
        vm.AnimatedOnly = true;
        vm.ChannelIndex = 0;
        var project = Editor.ReadProject(Encoding.UTF8.GetBytes(vm.SerializeProject()));
        vm.Restore(project, null, false);
        if (!Render().SequenceEqual(pixels))
            throw new Exception("Round trip pixels differ");
        var before = vm.Json;
        var lang = vm.LanguageIndex;
        vm.LanguageIndex = Array.FindIndex(vm.Languages, l => l == "简体中文");
        Layout();
        if (InsertText.Content?.ToString() != "+ 文字" || vm.Json != before)
            throw new Exception("Language switch failed");
        vm.LanguageIndex = lang;
        TrackScroll.Offset = default;
        Click(GraphToggle);
        if (!Curves.IsVisible)
            throw new Exception("Graph toggle failed");
        void DragCurve(double sec, double value, Point offset)
        {
            double x = 85 + sec / 5 * (Curves.Bounds.Width - 111);
            double y = 36 + (368.8 - value) / 297.6 * (Curves.Bounds.Height - 64);
            var p = Curves.TranslatePoint(new Point(x, y), this)!.Value;
            this.MouseMove(p);
            this.MouseDown(p, MouseButton.Left);
            this.MouseMove(p + offset, RawInputModifiers.LeftMouseButton);
            this.MouseUp(p + offset, MouseButton.Left);
            Layout();
        }
        var old = vm.SelectedChannel.Value;
        DragCurve(3 - 2.0 / 3, 340, new Point(32, 42));
        if (old == vm.SelectedChannel.Value || vm.Json == before)
            throw new Exception("Graph handle drag failed " + vm.Status + vm.KeysOf("x"));
        var adjustedCurve = vm.Json;
        DragCurve(3, 340, new Point(40, 12));
        if (vm.Json == adjustedCurve || vm.Frame <= 90)
            throw new Exception("Graph key drag failed");
        vm.History(true);
        vm.Frame = 60;
        var clean = Render();
        Click(OvalMask);
        var masked = Render();
        if (clean.SequenceEqual(masked))
            throw new Exception("Oval mask failed");
        vm.Feather = "12";
        vm.Inverted = true;
        vm.MaskAction("apply");
        if (Render().SequenceEqual(masked))
            throw new Exception("Mask invert failed");
        vm.MaskAction("key");
        if (vm.Selected!["masks"]![0]!["keys"]!.AsArray().Count != 2)
            throw new Exception("Path key failed");
        Paths.Refresh();
        double sc = Math.Min(Paths.Bounds.Width / 960, Paths.Bounds.Height / 540);
        var tip = new Point(Paths.Bounds.Width / 2 + (vm.TransformRows[0].Initial + 384 - 480) * sc, Paths.Bounds.Height / 2 + (240 + 67.5 - 270) * sc);
        if (!Paths.Begin(tip, 0))
            throw new Exception("Mask vertex not found");
        Paths.Move(tip + new Point(16, 8));
        Paths.Commit();
        var pathKeys = vm.Selected!["masks"]![0]!["keys"]!;
        if (pathKeys[0]!["vertices"]!.ToJsonString() == pathKeys[1]!["vertices"]!.ToJsonString())
            throw new Exception("Path edit did not animate");
        Click(PathToggle);
        vm.AddMask();
        vm.MaskIndex = 1;
        vm.MaskAction("remove");
        vm.MaskAction("remove");
        if (!clean.SequenceEqual(Render()))
            throw new Exception("Mask removal failed");
        vm.Add(Demo.Object(new
        {
            id = vm.NextId,
            name = "Control",
            source = "null"
        }));
        Set(0, 60, "35");
        vm.Selection = 1;
        vm.ParentChoice = 1;
        vm.ApplyParent();
        var parented = Render();
        if (clean.SequenceEqual(parented))
            throw new Exception("Parent transform failed");
        vm.Selection = 0;
        if (vm.Parents.Length != 1)
            throw new Exception("Descendant offered as parent");
        var intact = vm.Json;
        bool blocked = false;
        try
        {
            vm.Precompose(1, "Incomplete");
        }
        catch (InvalidOperationException) { blocked = true; }
        if (!blocked || intact != vm.Json)
            throw new Exception("Split parent chain");
        vm.Precompose(2, "Title motion");
        if (!vm.IsComp || !vm.HasLayer)
            throw new Exception("Precompose failed");
        var nested = Render();
        vm.EnterComp();
        vm.Selection = 1;
        vm.LayerName = "Motion title";
        vm.ApplyText();
        var saved = Editor.ReadProject(Encoding.UTF8.GetBytes(vm.SerializeProject()));
        vm.ExitComp();
        vm.History(true);
        if (!vm.Inside || vm.LayerName == "Motion title")
            throw new Exception("Nested undo failed");
        vm.History(false);
        vm.Restore(saved, null, false);
        vm.Frame = 60;
        if (!vm.IsComp || !nested.SequenceEqual(Render()))
            throw new Exception("Nested save/reopen failed");
        vm.EnterComp();
        vm.Selection = 1;
        vm.Frame = 60;
        if (vm.LayerName != "Motion title")
            throw new Exception("Nested title lost");
        vm.ChannelIndex = 0;
        Console.WriteLine("Graph, masks, path keys, parenting, nested editing and history passed");
        vm.RenderRequested += Request;
        Request();
        WaitForPreview();
        Layout();
        this.CaptureRenderedFrame()!.Save(screenshot, PngBitmapEncoderOptions.Default);
        Console.WriteLine("Empty project, text, property lanes, key drag, interpolation, effects, save/reopen, localization passed");
    }
}
