using System.Globalization;
using Oak.Application;
using Xunit;

public sealed class CaptionTypographyTests
{
    [Theory]
    [InlineData(720, "27")]
    [InlineData(1080, "40.5")]
    [InlineData(2160, "81")]
    public void PointSizeUsesSequenceHeight(int height, string expected)
    {
        Assert.Equal(expected, CaptionTypography.Points(.05, height, CultureInfo.InvariantCulture));
        Assert.True(CaptionTypography.TryFraction(expected, .08, height, CultureInfo.InvariantCulture, out double result));
        Assert.Equal(.05, result, 12);
    }

    [Fact]
    public void EditingColorDoesNotRoundExistingFontSize()
    {
        const double original = .047123456789;
        var culture = CultureInfo.GetCultureInfo("de-DE");
        string display = CaptionTypography.Points(original, 1080, culture);
        Assert.Contains(",", display);
        Assert.True(CaptionTypography.TryFraction(display, original, 1080, culture, out double preserved));
        Assert.Equal(original, preserved);
        foreach (var text in new[] { "40.5", "40,5" })
        {
            Assert.True(CaptionTypography.TryFraction(text, original, 1080, culture, out double size));
            Assert.Equal(.05, size, 12);
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("NaN")]
    [InlineData("Infinity")]
    [InlineData("-4")]
    [InlineData("0")]
    [InlineData("810.001")]
    public void RejectsInvalidPointSizes(string input)
    {
        Assert.False(CaptionTypography.TryFraction(input, .05, 1080, CultureInfo.InvariantCulture, out double value));
        Assert.Equal(.05, value);
    }

    [Fact]
    public void HandlesFrameLimitAndInvalidSequence()
    {
        var culture = CultureInfo.InvariantCulture;
        Assert.True(CaptionTypography.TryFraction("810", .05, 1080, culture, out double max));
        Assert.Equal(1d, max);
        Assert.False(CaptionTypography.TryFraction("12", .05, 0, culture, out _));
        Assert.False(CaptionTypography.TryFraction("12", double.NaN, 1080, culture, out _));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionTypography.Points(.05, 0, culture));
        Assert.Throws<ArgumentOutOfRangeException>(() => CaptionTypography.Points(-1, 1080, culture));
    }

    [Fact]
    public void FamilyListPreservesMissingAndExistingSpelling()
    {
        var installed = new[] { "Noto Sans", "", "Arial", "arial" };
        var missing = CaptionTypography.Families(installed, "Absent");
        Assert.Equal(4, missing.Length);
        Assert.Equal("", missing[0].Name);
        Assert.True(missing[1].Missing);
        Assert.Equal("Absent", missing[1].Name);
        var known = CaptionTypography.Families(installed, "ARIAL");
        Assert.Equal(3, known.Length);
        Assert.Equal("ARIAL", known[1].Name);
        Assert.DoesNotContain(known, f => f.Missing);
        Assert.Single(CaptionTypography.Families([], ""));
    }
}
