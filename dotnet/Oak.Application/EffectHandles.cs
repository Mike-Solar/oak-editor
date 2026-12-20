using System.Globalization;

namespace Oak.Application;

/// <summary>Geometry frozen at pointer-down. Deltas are cumulative sequence pixels,
/// independent of viewport zoom, preview resolution and DPI.</summary>
public sealed class EffectHandles
{
    // Clockwise from top left, followed by the transform's move handle.
    private static readonly (int X, int Y)[] Directions =
        [(-1, -1), (0, -1), (1, -1), (1, 0), (1, 1), (0, 1), (-1, 1), (-1, 0), (0, 0)];

    private readonly int width, height;
    private readonly bool crop, uniform;
    private readonly double left, top, right, bottom, sin, cos;
    private readonly (double X, double Y) position, scale, anchor;

    public IReadOnlyList<(double X, double Y)> Points { get; }

    public EffectHandles(bool crop, int width, int height, IReadOnlyDictionary<string, string> values)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        this.crop = crop;
        this.width = width;
        this.height = height;
        double Side(string key) => Math.Clamp(Number(values.GetValueOrDefault(key), 0), 0, 1);
        (double, double) Pair(string key, double fallback)
        {
            var parts = values.GetValueOrDefault(key)?.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
            return parts is [var x, var y] ? (Number(x, fallback), Number(y, fallback)) : (fallback, fallback);
        }

        if (crop)
        {
            // Even with fill_in, editing happens in pre-fill source coordinates.
            left = Side("left_in");
            top = Side("top_in");
            right = Side("right_in");
            bottom = Side("bottom_in");
        }
        else
        {
            position = Pair("pos_in", 0);
            anchor = Pair("anchor_in", 0);
            scale = Pair("scale_in", 1);
            var flag = values.GetValueOrDefault("uniform_scale_in");
            uniform = bool.TryParse(flag, out bool enabled) ? enabled : Number(flag, 1) != 0;
            (sin, cos) = Math.SinCos(Number(values.GetValueOrDefault("rot_in"), 0) % 360 * Math.PI / 180);
        }
        var points = new (double, double)[crop ? 8 : 9];
        for (int i = 0; i < points.Length; i++)
        {
            var (x, y) = Directions[i];
            if (crop)
            {
                points[i] = (width * (left + (1 - left - right) * (x + 1) / 2),
                    height * (top + (1 - top - bottom) * (y + 1) / 2));
                continue;
            }
            // MatrixGenerator applies T(position) R S T(-anchor) about the frame center.
            double u = (x * width / 2d - anchor.X) * scale.X;
            double v = (y * height / 2d - anchor.Y) * (uniform ? scale.X : scale.Y);
            points[i] = (width / 2d + position.X + cos * u - sin * v,
                height / 2d + position.Y + sin * u + cos * v);
        }
        Points = Array.AsReadOnly(points);
    }

    private static double Number(string? text, double fallback) =>
        double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n)
            ? n : fallback;

    public IReadOnlyDictionary<string, string> Drag(int index, double dx, double dy)
    {
        if ((uint)index >= Points.Count) throw new ArgumentOutOfRangeException(nameof(index));
        if (!double.IsFinite(dx)) throw new ArgumentOutOfRangeException(nameof(dx));
        if (!double.IsFinite(dy)) throw new ArgumentOutOfRangeException(nameof(dy));
        var result = new Dictionary<string, string>();
        if (dx == 0 && dy == 0) return result;
        var (x, y) = Directions[index];
        if (crop)
        {
            void Change(string key, double initial, double delta, double opposite)
            {
                if (delta == 0) return;
                double next = Math.Clamp(initial + delta, 0, 1 - opposite);
                if (next != initial) result[key] = next.ToString("R", CultureInfo.InvariantCulture);
            }
            if (x < 0) Change("left_in", left, dx / width, right);
            if (x > 0) Change("right_in", right, -dx / width, left);
            if (y < 0) Change("top_in", top, dy / height, bottom);
            if (y > 0) Change("bottom_in", bottom, -dy / height, top);
        }
        else if (index == 8)
        {
            result["pos_in"] = FormattableString.Invariant($"{position.X + dx:R} {position.Y + dy:R}");
        }
        else
        {
            // Undo rotation only. Project onto the active local axes, leaving the
            // pivot fixed. A handle coincident with the pivot has no leverage.
            double u = cos * dx + sin * dy, v = cos * dy - sin * dx;
            double ax = x == 0 ? 0 : x * width / 2d - anchor.X;
            double ay = y == 0 ? 0 : y * height / 2d - anchor.Y;
            double sx = scale.X, sy = scale.Y;
            // A singular matrix makes Quercus bypass the transform entirely.
            const double minimum = 0.0001;
            if (uniform)
            {
                double lengthSquared = ax * ax + ay * ay;
                if (lengthSquared == 0) return result;
                sx = Math.Max(minimum, sx + (ax * u + ay * v) / lengthSquared);
                // The disabled Y input is retained for switching back to independent scale.
            }
            else
            {
                if (ax != 0) sx = Math.Max(minimum, sx + u / ax);
                if (ay != 0) sy = Math.Max(minimum, sy + v / ay);
            }
            if (sx != scale.X || sy != scale.Y)
                result["scale_in"] = FormattableString.Invariant($"{sx:R} {sy:R}");
        }
        return result;
    }
}
