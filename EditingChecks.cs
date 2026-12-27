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
        vm.RenderRequested += Request;
        Request();
        WaitForPreview();
        Layout();
        this.CaptureRenderedFrame()!.Save(screenshot, PngBitmapEncoderOptions.Default);
        Console.WriteLine("Empty project, text, property lanes, key drag, interpolation, effects, save/reopen, localization passed");
    }
}
