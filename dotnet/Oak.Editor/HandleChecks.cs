using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Input.Raw;
using Avalonia.VisualTree;
using Quercus;

internal sealed partial class Workspace
{
    private async Task VerifyHandles(ulong sequenceId)
    {
        var block = document.Tracks(sequenceId).First(t => t.Media == TrackMedia.Video && t.Index == 0)
            .Blocks.First(b => b.IsClip);
        sequenceViewer.Seek(0);
        Inspect(block.Id);
        UpdateLayout();
        void Click(Button b) => b.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        T Find<T>(string tag) where T : Control =>
            effectStack.GetVisualDescendants().OfType<T>().Single(c => Equals(c.Tag, tag));
        async Task Add(string kind)
        {
            var name = "org.olivevideoeditor.Olive." + kind;
            Click(effectLibrary.Children.OfType<Button>().Single(b => Equals(b.Tag, name)));
            await sequenceViewer.Pending;
            UpdateLayout();
            sequenceViewer.IdleOverlay();
            if (!sequenceViewer.EditingOverlay) throw new Exception($"Missing {kind} controls {status.Text}");
        }
        await Add("transform");
        var uniform = Find<CheckBox>("uniform_scale_in");
        if (uniform.IsChecked != true || Find<TextBox>("scale_in:1").IsEnabled)
            throw new Exception("Linked scale defaults");
        uniform.IsChecked = false;
        await sequenceViewer.Pending;
        UpdateLayout();
        if (!Find<TextBox>("scale_in:1").IsEnabled) throw new Exception("Independent scale disabled");
        sequenceViewer.IdleOverlay();
        sequenceViewer.DragGuide(this, .5, .99, .5, .75);
        var scale = document.Parameters(graph!, selectedEffect!.Value).Single(p => p.Id == "scale_in");
        if (scale.Value.Split(' ') is not ["1", var y] || y == "1") throw new Exception($"Scale {scale.Value}");
        await sequenceViewer.Pending;
        await Add("crop");
        if (Find<CheckBox>("fill_in").IsChecked != false) throw new Exception("Fill must be optional");
        long before = EditHistory.Position;
        sequenceViewer.DragGuide(this, .002, .002, .15, .20);
        var fields = document.Parameters(graph!, selectedEffect!.Value);
        if (EditHistory.Position != before + 1 || fields.Count(f => f.Id is "left_in" or "top_in" && f.Value != "0") != 2)
            throw new Exception($"Crop drag {status.Text}");
        Click(undo);
        if (EditHistory.Position != before || document.Parameters(graph!, selectedEffect!.Value)
            .Any(f => f.Id is "left_in" or "top_in" && f.Value != "0")) throw new Exception("Crop undo");
        UpdateLayout();
        Find<CheckBox>("fill_in").IsChecked = true;
        if (document.Parameters(graph!, selectedEffect!.Value).Single(f => f.Id == "fill_in").Value != "1")
            throw new Exception("Fill checkbox");
        await sequenceViewer.Pending;
        Console.WriteLine("BUILTIN_HANDLES_OK");
    }
}

internal sealed partial class Viewer
{
    internal void DragGuide(Window window, double x, double y, double toX, double toY)
    {
        Point At(double u, double v) => plane.TranslatePoint(new Point(u * plane.Width, v * plane.Height), window)
            ?? throw new Exception("Detached video surface");
        using var pointer = new Pointer(7, PointerType.Mouse, true);
        surface.RaiseEvent(new PointerPressedEventArgs(surface, pointer, window, At(x,y), 0,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.LeftButtonPressed), KeyModifiers.None, 1));
        if (pointer.Captured != surface) throw new Exception("Guide did not capture pointer");
        surface.RaiseEvent(new PointerEventArgs(PointerMovedEvent, surface, pointer, window, At(toX,toY), 1,
            new(RawInputModifiers.LeftMouseButton, PointerUpdateKind.Other), KeyModifiers.None));
        surface.RaiseEvent(new PointerReleasedEventArgs(surface, pointer, window, At(toX,toY), 2,
            new(RawInputModifiers.None, PointerUpdateKind.LeftButtonReleased), KeyModifiers.None, MouseButton.Left));
        if (pointer.Captured != null) throw new Exception("Guide did not release pointer");
    }
}
