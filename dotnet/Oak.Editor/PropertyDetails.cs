using System.Globalization;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed class PropertyDetails : StackPanel
{
    internal sealed record ResolutionPreset(string Label, int Width, int Height)
    {
        public override string ToString() => Label;
    }

    internal sealed record FrameRatePreset(string Label, Rational Rate)
    {
        public override string ToString() => Label;
    }

    internal PropertyDetails() => Spacing = 8;

    internal static string Text(string zh, string en) => Labels.Chinese ? zh : en;

    internal void Section(string title) => Children.Add(new TextBlock
    {
        Text = title,
        FontWeight = FontWeight.SemiBold,
        Margin = new Thickness(0, Children.Count == 0 ? 0 : 8, 0, 0)
    });

    internal void Entry(string title) => Children.Add(new SelectableTextBlock
    {
        Text = title,
        FontWeight = FontWeight.SemiBold,
        TextWrapping = TextWrapping.Wrap,
        Margin = new Thickness(0, 4, 0, 0)
    });

    internal void Detail(string label, string value)
    {
        var name = new TextBlock
        {
            Text = label,
            Opacity = .75,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(0, 0, 12, 0)
        };
        var content = new SelectableTextBlock { Text = value, TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(content, label);
        var row = new Grid { ColumnDefinitions = new("Auto,*") };
        Grid.SetColumn(content, 1);
        row.Children.Add(name);
        row.Children.Add(content);
        Children.Add(row);
    }

    internal static string Aspect(int width, int height)
    {
        static long Gcd(long a, long b)
        {
            while (b != 0) (a, b) = (b, a % b);
            return a;
        }
        long divisor = Gcd(width, height);
        string ratio = FormattableString.Invariant($"{width / divisor}:{height / divisor}");
        decimal value = (decimal)width / height;
        return FormattableString.Invariant($"{ratio} ({value:0.####})");
    }

    internal static string Fps(Rational rate)
    {
        if (rate.Denominator == 1)
            return FormattableString.Invariant($"{rate.Numerator} fps");
        decimal value = (decimal)rate.Numerator / rate.Denominator;
        return FormattableString.Invariant($"{rate.Numerator}/{rate.Denominator} fps ({value:0.###})");
    }

    private static string WorkingSpace(string value) => value == "acescg" ? "ACEScg" : value;

    private static string Gamut(string value) => value switch
    {
        "srgb" => "sRGB",
        "displayp3" => "Display P3",
        "bt2020" => "BT.2020",
        _ => value
    };

    private static string Transfer(string value) => value switch
    {
        "srgb" => "sRGB",
        "gamma22" => "Gamma 2.2",
        "pq" => "PQ",
        "hlg" => "HLG",
        _ => value
    };

    internal void AddSequence(Sequence sequence, long frames, IReadOnlyList<TimelineTrack> tracks,
        Captions captions, ProjectSettings? colour = null)
    {
        int videoTracks = tracks.Count(track => track.Media == TrackMedia.Video);
        int audioTracks = tracks.Count(track => track.Media == TrackMedia.Audio);
        long videoClips = tracks.Where(track => track.Media == TrackMedia.Video)
            .Sum(track => (long)track.Blocks.Count(block => block.IsClip));
        long audioClips = tracks.Where(track => track.Media == TrackMedia.Audio)
            .Sum(track => (long)track.Blocks.Count(block => block.IsClip));
        long cues = captions.Tracks.Sum(track => (long)track.Cues.Count);
        Entry(sequence.Name);
        Detail(Text("尺寸", "Dimensions"), FormattableString.Invariant($"{sequence.Width} × {sequence.Height}"));
        Detail(Text("宽高比", "Aspect ratio"), Aspect(sequence.Width, sequence.Height));
        Detail(Text("帧率", "Frame rate"), Fps(sequence.FrameRate));
        Detail(Text("扫描方式", "Scan"), sequence.Interlaced ? Labels.Interlaced : Text("逐行扫描", "Progressive"));
        Detail(Labels.Duration, Timecode.Format(frames, sequence.FrameRate));
        Detail(Labels.FrameCount, frames.ToString(CultureInfo.InvariantCulture));
        Detail(Text("视频轨", "Video tracks"), videoTracks.ToString(CultureInfo.InvariantCulture));
        Detail(Text("音频轨", "Audio tracks"), audioTracks.ToString(CultureInfo.InvariantCulture));
        Detail(Text("字幕轨", "Caption tracks"), captions.Tracks.Count.ToString(CultureInfo.InvariantCulture));
        Detail(Text("视频片段", "Video clips"), videoClips.ToString(CultureInfo.InvariantCulture));
        Detail(Text("音频片段", "Audio clips"), audioClips.ToString(CultureInfo.InvariantCulture));
        Detail(Text("字幕提示", "Caption cues"), cues.ToString(CultureInfo.InvariantCulture));
        if (colour is not { } settings) return;
        if (!string.IsNullOrWhiteSpace(settings.Working))
            Detail(Text("工作色彩空间", "Working space"), WorkingSpace(settings.Working));
        if (!string.IsNullOrWhiteSpace(settings.Gamut) && !string.IsNullOrWhiteSpace(settings.Transfer))
            Detail(Text("输出色彩", "Output colour"), $"{Gamut(settings.Gamut)} · {Transfer(settings.Transfer)}");
    }

    internal void AddSource(Footage source)
    {
        string name = Path.GetFileName(source.Path);
        Entry(name.Length == 0 ? FormattableString.Invariant($"{Text("素材", "Source")} {source.Id}") : name);
        bool video = source.Width > 0 && source.Height > 0;
        if (video)
        {
            Detail(Text("视频", "Video"), FormattableString.Invariant(
                $"{source.Width} × {source.Height} · {Aspect(source.Width, source.Height)}"));
            if (source.Rate.Numerator > 0 && source.Rate.Denominator > 0)
                Detail(Text("帧率", "Frame rate"), Fps(source.Rate));
        }
        if (source.Length.Numerator > 0 && source.Length.Denominator > 0)
        {
            if (video && source.Rate.Numerator > 0 && source.Rate.Denominator > 0)
            {
                long frames = FrameTime.Count(source.Length, source.Rate);
                Detail(Labels.Duration, FormattableString.Invariant(
                    $"{Timecode.Format(frames, source.Rate)} · {frames} {Labels.FrameCount}"));
            }
            else
            {
                decimal seconds = (decimal)source.Length.Numerator / source.Length.Denominator;
                string value = FormattableString.Invariant($"{seconds:0.###} s");
                if (source.Length.Numerator % source.Length.Denominator != 0)
                    value += FormattableString.Invariant($" · {source.Length.Numerator}/{source.Length.Denominator} s");
                Detail(Labels.Duration, value);
            }
        }
        if (source.HasAudio) Detail(Text("音频", "Audio"), Text("存在", "Present"));
    }

    internal static ResolutionPreset[] ResolutionPresets() =>
    [
        new(Text("自定义", "Custom"), 0, 0),
        new("1280 × 720 (HD)", 1280, 720),
        new("1920 × 1080 (Full HD)", 1920, 1080),
        new("2048 × 1080 (DCI 2K)", 2048, 1080),
        new("2560 × 1440 (QHD)", 2560, 1440),
        new("3840 × 2160 (UHD 4K)", 3840, 2160),
        new("4096 × 2160 (DCI 4K)", 4096, 2160),
        new("7680 × 4320 (UHD 8K)", 7680, 4320),
        new("1080 × 1920 (Vertical Full HD)", 1080, 1920),
        new("1080 × 1080 (Square)", 1080, 1080)
    ];

    internal static FrameRatePreset[] FrameRatePresets()
    {
        Rational[] rates =
        [
            default, new(24000, 1001), new(24, 1), new(25, 1), new(30000, 1001), new(30, 1),
            new(48000, 1001), new(48, 1), new(50, 1), new(60000, 1001), new(60, 1),
            new(120000, 1001), new(120, 1)
        ];
        var result = new FrameRatePreset[rates.Length];
        result[0] = new(Text("自定义", "Custom"), default);
        for (int i = 1; i < rates.Length; i++) result[i] = new(Fps(rates[i]), rates[i]);
        return result;
    }

    internal static int ResolutionIndex(int width, int height)
    {
        var presets = ResolutionPresets();
        for (int i = 1; i < presets.Length; i++)
            if (presets[i].Width == width && presets[i].Height == height) return i;
        return 0;
    }

    internal static int FrameRateIndex(Rational rate)
    {
        var presets = FrameRatePresets();
        for (int i = 1; i < presets.Length; i++)
            if (presets[i].Rate.Numerator == rate.Numerator && presets[i].Rate.Denominator == rate.Denominator) return i;
        return 0;
    }
}
