using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Oak.Application;

internal sealed partial class Workspace
{
    private EyedropperGesture? eyedropper;

    private sealed class EyedropperGesture(Action<RgbaColor> preview, Action<bool> end)
    {
        internal Action<RgbaColor> Preview { get; } = preview;
        internal Action<bool> End { get; } = end;
    }

    private void AttachEyedropperInput(Window window)
    {
        window.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (eyedropper == null) return;
            e.Handled = true;
            if (e.Key == Key.Escape) EndEyedropper(false);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(PointerMovedEvent, (_, e) =>
        {
            if (eyedropper is not { } gesture) return;
            e.Handled = true;
            if (TryEyedropperColor(e, out var color)) gesture.Preview(color);
        }, RoutingStrategies.Tunnel);
        window.AddHandler(PointerPressedEvent, (_, e) =>
        {
            if (eyedropper is not { } gesture) return;
            e.Handled = true;
            if (e.GetCurrentPoint(window).Properties.IsLeftButtonPressed && TryEyedropperColor(e, out var color))
            {
                gesture.Preview(color);
                EndEyedropper(true);
            }
            else EndEyedropper(false);
        }, RoutingStrategies.Tunnel);
        window.Closed += (_, _) => EndEyedropper(false);
    }

    private void BeginEyedropper(Func<bool> begin, Action<RgbaColor> preview, Action<bool> end)
    {
        if (eyedropper != null) return;
        // The preview ABI returns either sRGB or PQ BT.2020 regardless of
        // project export settings. Read the signal from the selected frame.
        transport.Stop();
        sequenceViewer.EndOverlay();
        bool begun = false;
        try
        {
            bool source = sourceViewer.BeginEyedropper();
            bool sequence = sequenceViewer.BeginEyedropper();
            if (!source && !sequence) throw new InvalidOperationException(Labels.Chinese ? "请先在查看器中显示画面" : "Display a frame in a viewer first");
            begun = begin();
            if (!begun)
            {
                sourceViewer.EndEyedropper();
                sequenceViewer.EndEyedropper();
                return;
            }
            eyedropper = new(preview, end);
            status.Text = Labels.Translate("parameter.eyedropper_help",
                Labels.Chinese ? "在素材或序列查看器中取色，按 Esc 取消" : "Pick a pixel in the source or sequence viewer · Esc cancels");
        }
        catch
        {
            sourceViewer.EndEyedropper();
            sequenceViewer.EndEyedropper();
            if (begun) end(false);
            throw;
        }
    }

    private bool TryEyedropperColor(PointerEventArgs e, out RgbaColor color) =>
        sourceViewer.TryEyedropperColor(e, out color) || sequenceViewer.TryEyedropperColor(e, out color);

    private void EndEyedropper(bool commit)
    {
        if (eyedropper is not { } gesture) return;
        eyedropper = null;
        sourceViewer.EndEyedropper();
        sequenceViewer.EndEyedropper();
        status.Text = commit ? "" : Labels.Cancelled;
        gesture.End(commit);
    }
}
