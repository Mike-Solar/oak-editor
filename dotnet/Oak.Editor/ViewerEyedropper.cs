using Avalonia.VisualTree;
using Avalonia.Input;
using Oak.Application;

internal sealed partial class Viewer
{
    private Picture? eyedropperSnapshot;
    private Cursor? eyedropperCursor, cursorBeforeEyedropper;

    internal bool BeginEyedropper()
    {
        EndEyedropper();
        if (!plane.IsEffectivelyVisible || !Displayed || Volatile.Read(ref shown) is not { } picture) return false;
        if (picture.Frame.External != null) return false;
        eyedropperSnapshot = picture;
        cursorBeforeEyedropper = Cursor;
        eyedropperCursor = new Cursor(StandardCursorType.Cross);
        Cursor = eyedropperCursor;
        return true;
    }

    internal bool TryEyedropperColor(PointerEventArgs e, out RgbaColor color)
    {
        color = default;
        if (eyedropperSnapshot is not { } picture || !plane.IsEffectivelyVisible ||
            !ReferenceEquals(picture, Volatile.Read(ref shown)) ||
            e.Source is not Avalonia.Visual origin ||
            (origin != this && !origin.GetVisualAncestors().Contains(this))) return false;
        var point = e.GetPosition(plane);
        var frame = picture.Frame;
        if (!EyedropperColorMath.TryPixel(point.X, point.Y, plane.Bounds.Width, plane.Bounds.Height,
                frame.Width, frame.Height, out int column, out int row)) return false;
        color = EyedropperColorMath.ColorAt(frame, column, row);
        return true;
    }

    internal void EndEyedropper()
    {
        eyedropperSnapshot = null;
        if (eyedropperCursor == null) return;
        Cursor = cursorBeforeEyedropper;
        cursorBeforeEyedropper = null;
        eyedropperCursor.Dispose();
        eyedropperCursor = null;
    }
}
