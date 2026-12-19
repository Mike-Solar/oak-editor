using Quercus;

namespace Oak.Application;

public static class FrameTime
{
    // Container ticks may be coarser than a frame boundary. Round at the
    // original video rate first, then cover that duration on the target grid.
    public static Rational SourceLength(Rational duration, Rational nativeRate)
    {
        if (!Positive(duration) || !Positive(nativeRate)) return default;
        var n = (Int128)duration.Numerator * nativeRate.Numerator;
        var d = (Int128)duration.Denominator * nativeRate.Denominator;
        long frames = Math.Max(1, checked((long)((n + d / 2) / d)));
        return new(checked(frames * nativeRate.Denominator), nativeRate.Numerator);
    }

    public static long Count(Rational duration, Rational rate)
    {
        if (!Positive(duration) || !Positive(rate)) return 0;
        var n = (Int128)duration.Numerator * rate.Numerator;
        var d = (Int128)duration.Denominator * rate.Denominator;
        return checked((long)((n + d - 1) / d));
    }

    // The sample just before a fractional frame boundary still belongs to
    // the previous frame. Resume at the first sample inside the target frame.
    public static long FirstSample(long frame, Rational rate) =>
        Count(new(checked(frame * rate.Denominator), rate.Numerator), new(48000, 1));

    private static bool Positive(Rational time) => time.Numerator > 0 && time.Denominator > 0;
}
