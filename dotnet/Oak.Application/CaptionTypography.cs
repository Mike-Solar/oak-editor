using System.Globalization;

namespace Oak.Application;

/// <summary>Quercus stores a fraction of the sequence height and renders at
/// 72 points per 96 pixels. Display size is independent of desktop DPI.</summary>
public static class CaptionTypography
{
    public static string Points(double fraction, int height, CultureInfo culture)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        if (fraction is not (> 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(fraction));
        double pt = fraction * height * .75;
        return pt.ToString(pt < .001 ? "G6" : "0.###", culture);
    }

    public static bool TryFraction(string? text, double original, int height, CultureInfo culture, out double value)
    {
        value = original;
        if (height <= 0 || original is not (> 0 and <= 1)) return false;
        // A color-only edit must never quantize the existing font size.
        if (text?.Trim() == Points(original, height, culture)) return true;
        if (!double.TryParse(text, NumberStyles.Float, culture, out double points) &&
            !double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out points))
            return false;
        double fraction = points / (height * .75);
        if (fraction is not (> 0 and <= 1)) return false;
        value = fraction;
        return true;
    }

    public readonly record struct Family(string Name, bool Missing);

    public static Family[] Families(IEnumerable<string> installed, string current)
    {
        var names = new SortedSet<string>(installed.Where(name => !string.IsNullOrWhiteSpace(name)),
            StringComparer.OrdinalIgnoreCase);
        var choices = new List<Family> { new("", false) };
        if (current.Length != 0)
        {
            // Preserve original casing and spelling even if the OS resolves
            // this family under a slightly different name.
            if (names.Remove(current)) names.Add(current);
            else choices.Add(new(current, true));
        }
        choices.AddRange(names.Select(name => new Family(name, false)));
        return choices.ToArray();
    }
}
