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
    protected override void OnPointerPressed(PointerPressedEventArgs e)
    {
        var p = e.GetPosition(this);
        if (p.Y >= Ruler && DataContext is Editor editor)
            editor.Selection = (int)((p.Y - Ruler) / Row);
        if (p.X < Left)
            return;
        e.Pointer.Capture(this);
        Seek(p.X);
    }
    protected override void OnPointerMoved(PointerEventArgs e)
    {
        if (e.Pointer.Captured == this)
            Seek(e.GetPosition(this).X);
    }
    protected override void OnPointerReleased(PointerReleasedEventArgs e) => e.Pointer.Capture(null);
}
