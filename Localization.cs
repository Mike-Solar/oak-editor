global using OakPaths = OakEffects.LanguagePaths;
using Avalonia;
using Avalonia.Controls;
using Oak.Application;
using YamlDotNet.Serialization;

namespace OakEffects;

// LanguagePacks only needs the application data root. Keep overrides
// independent from Oak Editor's project and library settings.
internal sealed class LanguagePaths
{
    public static LanguagePaths Current { get; } = new();
    public string Data => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
        Environment.SpecialFolderOption.DoNotVerify), "oak-effects");
}
internal static class L
{
    static string Preference => Path.Combine(LanguagePaths.Current.Data, "language");
    static string Requested()
    {
        if (Environment.GetEnvironmentVariable("OAK_EFFECTS_LANGUAGE") is { } code)
            return code;
        try
        {
            return File.Exists(Preference) ? File.ReadAllText(Preference).Trim() : "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }
    static readonly LanguagePacks Packs = new([Path.Combine(AppContext.BaseDirectory, "i18n"), LanguagePacks.PersonalDirectory], Requested());
    static readonly Dictionary<string, string> Keys = new(StringComparer.Ordinal);
    static readonly string[] Codes = Packs.Codes.ToArray();
    public static string[] Names => Codes.Select(Packs.Name).ToArray();
    public static int Index => Array.FindIndex(Codes, c => c.Equals(Packs.Active, StringComparison.OrdinalIgnoreCase));
    public static string T(string english) => Keys.TryGetValue(english, out var key) ? Packs.Get(key, english) : english;
    public static string Format(string english, params object[] args)
    {
        try
        {
            return string.Format(T(english), args);
        }
        catch (FormatException) { return string.Format(english, args); }
    }
    public static void Initialize(Application app)
    {
        using var source = typeof(L).Assembly.GetManifestResourceStream("Oak.i18n.en-US.yaml")!;
        using var reader = new StreamReader(source);
        var entries = new DeserializerBuilder().WithDuplicateKeyChecking().Build()
            .Deserialize<Dictionary<string, string>>(reader);
        foreach (var pair in entries)
            Keys.Add(pair.Value, pair.Key);
        Publish(app);
    }
    static void Publish(Application app)
    {
        foreach (var (fallback, key) in Keys)
            app.Resources[key] = Packs.Get(key, fallback);
    }
    public static void Select(int index)
    {
        if (index < 0 || index == Index)
            return;
        Packs.Select(Codes[index]);
        Publish(Application.Current!);
        if (Design.IsDesignMode || Application.Current?.ApplicationLifetime == null || Environment.GetEnvironmentVariable("OAK_EFFECTS_LANGUAGE") != null)
            return;
        Directory.CreateDirectory(LanguagePaths.Current.Data);
        File.WriteAllText(Preference, Packs.Active);
    }
}
public sealed partial class Editor
{
    public string[] Languages => L.Names;
    public int LanguageIndex
    {
        get => L.Index;
        set
        {
            if (value < 0 || value == L.Index)
                return;
            try
            {
                L.Select(value);
            }
            catch (Exception ex) { Status = ex.Message; }
            int current = EffectIndex;
            Rows = Layers.Reverse().Select(Row).ToArray();
            Fields();
            Notify(nameof(Status), nameof(LanguageIndex), nameof(ChannelNames), nameof(ModeName), nameof(Resolutions), nameof(FrameInfo),
                nameof(EffectNames), nameof(ExportLabel), nameof(Rows), nameof(Selection), nameof(Quality), nameof(ChannelIndex));
            EffectIndex = current;
            Notify(nameof(EffectIndex));
            TimelineChanged?.Invoke();
        }
    }
    public string[] EffectNames => Effects.Select(L.T).ToArray();
}
