using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Media;

namespace OakEffects;

// Each bar spans the layer's actual in/out points. The ruler and the keyframe
// markers share the same time-to-pixel mapping as hit testing.
public sealed class Timeline : Control
{
    const double Left = 218, Ruler = 30, Row = 32;
    static readonly IBrush Muted = Brush.Parse("#A1A8BC");
    static readonly IBrush CursorBrush = Brush.Parse("#F49BA7");
    static readonly Pen GridPen = new(Brush.Parse("#323642"));
    readonly Typeface font = new(FontFamily.Default);
    double Span => Math.Max(1, Bounds.Width - Left - 18);
    protected override Size MeasureOverride(Size available) =>
        new(0, Ruler + Row * ((DataContext as Editor)?.Rows.Count ?? 0));

    public override void Render(DrawingContext dc)
    {
        if (DataContext is not Editor e)
            return;
        dc.FillRectangle(Brush.Parse("#181B22"), Bounds.WithX(0).WithY(0));
        void Text(string text, double x, double y, IBrush color) =>
            dc.DrawText(new FormattedText(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, font, 12, color), new Point(x, y));
        double At(double sec) => Left + Math.Clamp(sec / e.Duration, 0, 1) * Span;
        Text("LAYER", 18, 8, Muted);
        int divisions = Math.Clamp((int)(Span / 90), 2, 12);
        for (int i = 0; i <= divisions; i++)
        {
            double t = i * e.Duration / divisions, x = At(t);
            dc.DrawLine(GridPen, new(x, 20), new(x, Bounds.Height));
            Text($"{t:0.##}s", x - (i == divisions ? 30 : 0), 4, Muted);
            if (i < divisions)
                for (int j = 1; j < 5; j++)
                {
                    var minor = x + Span * j / divisions / 5;
                    dc.DrawLine(GridPen, new(minor, 23), new(minor, Ruler));
                }
        }
        foreach (var row in e.Rows)
        {
            double y = Ruler + row.Index * Row;
            if (row.Index == e.Selection)
                dc.FillRectangle(Brush.Parse("#2B293E"), new Rect(0, y, Bounds.Width, Row));
            dc.DrawLine(GridPen, new(0, y), new(Bounds.Width, y));
            dc.FillRectangle(row.Color, new Rect(17, y + 10, 4, 12));
            using (dc.PushClip(new Rect(30, y, Left - 44, Row)))
                Text(row.Name, 31, y + 8, Brushes.White);
            double x = At(row.Start), w = Math.Max(0, At(row.End) - x);
            using (dc.PushOpacity(row.Index == e.Selection ? 0.82 : 0.45))
                dc.DrawRectangle(row.Color, null, new Rect(x, y + 5, w, Row - 10), 4, 4);
            foreach (var k in row.Keys.Where(k => k >= 0 && k <= e.Duration))
            {
                using (dc.PushTransform(Matrix.CreateRotation(Math.PI / 4) * Matrix.CreateTranslation(At(k), y + Row / 2)))
                    dc.FillRectangle(Brushes.White, new Rect(-3, -3, 6, 6));
            }
        }
        if (drag != null)
        {
            double pos = At(anchor + delta);
            dc.DrawLine(new Pen(Brushes.Cyan, 2), new(pos, 0), new(pos, Bounds.Height));
        }
        double head = At(e.Frame / e.Fps);
        dc.DrawLine(new Pen(CursorBrush, 1.5), new(head, 15), new(head, Bounds.Height));
        dc.DrawRectangle(CursorBrush, null, new Rect(head - 5, 14, 10, 13), 2, 2);
    }
    void Seek(double x)
    {
        if (DataContext is not Editor e)
            return;
        e.Playing = false;
        e.Frame = (int)Math.Round(Math.Clamp((x - Left) / Span, 0, 1) * e.Duration * e.Fps);
    }
    string? drag;
    double anchor, origin, delta;
    long version;
    int selection;
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        if (DataContext is not Editor editor)
            return;
        var p = e.GetPosition(this);
        int index = (int)Math.Floor((p.Y - Ruler) / Row);
        editor.Playing = false;
        if (index >= 0 && index < editor.Rows.Count)
            editor.Selection = index;
        if (p.X < Left)
            return;
        drag = null;
        if (index >= 0 && index < editor.Rows.Count)
        {
            var row = editor.Rows[index];
            double t = (p.X - Left) / Span * editor.Duration;
            double distance = 6 * editor.Duration / Span;
            double key = row.Keys.DefaultIfEmpty(double.PositiveInfinity).MinBy(k => Math.Abs(k - t));
            bool edge = Math.Abs((p.Y - Ruler) % Row - Row / 2) > 5;
            if (!edge && Math.Abs(key - t) <= distance)
            {
                drag = "Key";
                anchor = key;
            }
            else if (Math.Abs(t - row.Start) <= distance)
            {
                drag = "In";
                anchor = row.Start;
            }
            else if (Math.Abs(t - row.End) <= distance)
            {
                drag = "Out";
                anchor = row.End;
            }
            else if (e.KeyModifiers.HasFlag(KeyModifiers.Shift) && t >= row.Start && t < row.End)
            {
                drag = "Move";
                anchor = row.Start;
            }
            version = editor.Version;
            selection = editor.Selection;
            origin = p.X;
            delta = 0;
        }
        e.Pointer.Capture(this);
        if (drag == null)
            Seek(p.X);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured != this || DataContext is not Editor vm)
            return;
        double x = e.GetPosition(this).X;
        if (drag == null)
        {
            Seek(x);
            return;
        }
        delta = Math.Round((x - origin) / Span * vm.Duration * vm.Fps) / vm.Fps;
        vm.Status = $"{drag} · {anchor + delta:0.###} s";
        InvalidateVisual();
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e)
    {
        if (e.Pointer.Captured != this)
            return;
        if (drag != null && DataContext is Editor vm && vm.Version == version && vm.Selection == selection)
        {
            try
            {
                if (delta == 0)
                    Seek(e.GetPosition(this).X);
                else
                    vm.Retime(drag, delta, anchor);
                vm.Status = "Ready";
            }
            catch (Exception ex) { vm.Status = ex.Message; }
        }
        e.Pointer.Capture(null);
    }
    protected override void OnPointerCaptureLost(PointerCaptureLostEventArgs e)
    {
        drag = null;
        InvalidateVisual();
    }
}
