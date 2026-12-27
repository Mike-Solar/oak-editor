using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Avalonia.Media;
using Quercus;

namespace OakEffects;

public record LayerRow(int Index, string Name, string Kind, IBrush Color, IBrush Eye,
    double Start, double End, double[] Keys);
public record EffectRow(int Index, string Name, bool Enabled, EffectInput[] Inputs);
public sealed class EffectInput(int effect, string key, string value)
{
    public int Effect { get; } = effect;
    public string Key { get; } = key;
    public string Label => Key.EndsWith("_in", StringComparison.Ordinal) ? Key[..^3] : Key;
    public string Value { get; set; } = value;
}

public sealed partial class Editor : INotifyPropertyChanged, IDisposable
{
    private static readonly string[] Colors = ["#BAA4FF", "#69CEBA", "#78A6EE", "#FFB76B", "#DB8FB9"];
    private readonly Stack<(string Json, int Selected)> undo = new(), redo = new();
    private readonly Dictionary<string, string> files = new();
    private readonly List<(string Name, JsonObject Doc, double Fps)> scenes = new();
    private int sceneIndex, selection, frame, quality;
    private string error = "", backend = "", status = "Ready";
    private bool playing, exporting;
    private JsonObject doc = Demo.Project();
    private JsonObject Root => doc["root"]!.AsObject();
    private JsonArray Layers => Root["layers"]!.AsArray();
    public JsonObject? Selected => selection >= 0 && selection < Layers.Count ? Layers[Layers.Count - 1 - selection]!.AsObject() : null;
    public event PropertyChangedEventHandler? PropertyChanged;
    public event Action? RenderRequested;
    public event Action? TimelineChanged;

    // Keep one baseline per edited composition. Switching the AEP selector
    // must not hide an unsaved change in another composition.
    readonly Dictionary<int, string> baselines = new();
    readonly HashSet<int> dirty = new();
    public bool HasChanges => projectChanged || dirty.Count > 0;
    public string DisplayName => HasChanges ? DocumentName + " *" : DocumentName;

    void UpdateDirty()
    {
        if (baselines.TryGetValue(sceneIndex, out var saved) && saved != Json)
            dirty.Add(sceneIndex);
        else
            dirty.Remove(sceneIndex);
        Notify(nameof(DisplayName));
    }

    public Editor()
    {
        scenes.Add((DocumentName, doc, Fps));
        Reload();
    }
    public void Dispose() => Playing = false;
    void Notify(params string[] fields)
    {
        foreach (var f in fields)
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(f));
    }

    public string DocumentName { get; private set; } = "Solstice";
    public int Width => Root["size"]![0]!.GetValue<int>();
    public int Height => Root["size"]![1]!.GetValue<int>();
    public double Fps { get; private set; } = 30;
    public double Duration => Seconds(Root["duration"]!);
    public int Count => (int)Math.Clamp(Math.Ceiling(Duration * Fps), 1, int.MaxValue);
    public string Dimensions => $"{Width} × {Height}    /    {Fps:0.###} fps";
    public string FrameInfo => $"Frame {Frame + 1} / {Count}     ·     {Duration:0.###} s";
    public string Timecode
    {
        get
        {
            int fps = (int)Math.Round(Fps);
            return $"{Frame / fps / 3600:00}:{Frame / fps / 60 % 60:00}:{Frame / fps % 60:00}:{Frame % fps:00}";
        }
    }
    public int Frame
    {
        get => frame;
        set
        {
            int n = Math.Clamp(value, 0, Count - 1);
            if (frame == n)
                return;
            frame = n;
            Notify(nameof(Frame), nameof(FrameInfo), nameof(Timecode));
            if (!Playing)
                Fields();
            TimelineChanged?.Invoke();
            RenderRequested?.Invoke();
        }
    }
    public int Quality
    {
        get => quality;
        set
        {
            if (value is < 0 or > 3 || value == quality)
                return;
            quality = value;
            Notify(nameof(Quality));
            TimelineChanged?.Invoke();
            RenderRequested?.Invoke();
        }
    }
    public string[] Resolutions { get; } = ["Full", "Half", "Quarter", "Eighth"];
    public uint Divider => 1u << quality;
    public string Backend
    {
        get => backend; set
        {
            backend = value;
            Notify(nameof(Backend));
        }
    }
    public string Status
    {
        get => status; set
        {
            status = value;
            Notify(nameof(Status));
        }
    }
    public string Error
    {
        get => error; set
        {
            error = value;
            Notify(nameof(Error), nameof(HasError));
        }
    }
    public bool HasError => error.Length != 0;
    public bool HasAudio => AudioPreview.Audible(Root);
    public event Action? Paused;
    public bool Playing
    {
        get => playing;
        set
        {
            playing = value;
            if (!value)
                Paused?.Invoke();
            Notify(nameof(PlayIcon));
            TimelineChanged?.Invoke();
            if (!value)
                Fields();
        }
    }
    public Geometry PlayIcon => Geometry.Parse(Playing ? "M0,0 H4 V14 H0 Z M9,0 H13 V14 H9 Z" : "M2,0 L14,7 L2,14 Z");
    public bool Exporting
    {
        get => exporting; set
        {
            exporting = value;
            Notify(nameof(ExportLabel));
        }
    }
    public string ExportLabel => Exporting ? "Cancel export" : "Export MP4";
    public IReadOnlyList<LayerRow> Rows { get; private set; } = [];
    public IReadOnlyList<EffectRow> Stack { get; private set; } = [];
    public string LayerCount => Layers.Count.ToString();
    public bool HasLayer => Selected != null;
    public bool IsVector => Selected?["source"] is JsonObject s && s["vector"] != null;
    public bool IsText => Selected?["source"] is JsonObject s && s["text"] != null;
    public bool IsMedia => MediaKey != null;
    public string? MediaKey => Selected?["source"] is JsonObject s ? (s["media"] ?? s["audio"])?["name"]?.ToString() : null;
    public string LayerName { get; set; } = "";
    public string Caption { get; set; } = "";
    public string X { get; set; } = "";
    public string Y { get; set; } = "";
    public string Angle { get; set; } = "";
    public string Opacity { get; set; } = "";
    public string[] Effects { get; } = ["Gamma", "Blur", "Sharpen", "Saturation", "Invert", "EdgeDetect", "Mirror", "Flip", "MosaicFilter", "Dilate", "Erode", "Swirl", "WhiteBalance", "Wave", "Ripple", "DirBlur", "ChromaKey", "Despill", "Stroke", "Grade", "Clamp", "Opacity"];
    public int EffectIndex
    {
        get; set;
    }
    public bool CanUndo => undo.Count > 0;
    public bool CanRedo => redo.Count > 0;
    public string[] SceneNames => scenes.Select(s => s.Name).ToArray();
    public bool MultipleScenes => scenes.Count > 1;
    public int SceneIndex
    {
        get => sceneIndex;
        set
        {
            if (value < 0 || value >= scenes.Count || value == sceneIndex)
                return;
            if (sceneIndex >= 0 && sceneIndex < scenes.Count)
                scenes[sceneIndex] = (DocumentName, doc, Fps);
            sceneIndex = value;
            (DocumentName, doc, Fps) = scenes[value];
            undo.Clear();
            redo.Clear();
            frame = selection = 0;
            Reload();
        }
    }
    public int Selection
    {
        get => selection;
        set
        {
            if (value < 0 || value >= Layers.Count || value == selection)
                return;
            selection = value;
            Fields();
            Notify(nameof(Selection));
            TimelineChanged?.Invoke();
        }
    }
    public long Version
    {
        get; private set;
    }
    internal static double Seconds(JsonNode t) => t[0]!.GetValue<int>() / (double)t[1]!.GetValue<int>();
    private LayerRow Row(JsonNode? item, int i)
    {
        var l = item!.AsObject();
        var name = l["name"]?.ToString();
        var kind = l["source"] is JsonObject s ? s.First().Key : "null";
        var start = l["start"] is { } t ? Seconds(t) : 0;
        var keys = TracksOf(l).SelectMany(track => track)
            .Select(k => start + Seconds(k!["time"]!)).Distinct().ToArray();
        return new(i, string.IsNullOrWhiteSpace(name) ? $"Layer {l["id"]}" : name,
            CultureInfo.InvariantCulture.TextInfo.ToTitleCase(kind), Brush.Parse(Colors[i % Colors.Length]),
            Brush.Parse(l["enabled"]?.GetValue<bool>() == false ? "#555963" : "#D4D9E7"), start,
            l["end"] is { } end ? Seconds(end) : Duration, keys);
    }
    private void Reload()
    {
        Version++;
        UpdateDirty();
        playing = false;
        Paused?.Invoke();
        selection = Math.Clamp(selection, 0, Math.Max(0, Layers.Count - 1));
        frame = Math.Min(frame, Count - 1);
        Rows = Layers.Reverse().Select(Row).ToArray();
        Fields();
        Notify(nameof(Rows), nameof(Selection), nameof(CanUndo), nameof(CanRedo), nameof(Dimensions),
            nameof(FrameInfo), nameof(Timecode), nameof(LayerCount), nameof(DocumentName), nameof(PlayIcon));
        TimelineChanged?.Invoke();
        RenderRequested?.Invoke();
    }
    private string Scalar(string key, double fallback, double factor = 1)
    {
        var track = Selected?["curves"]?[key]?.AsArray();
        if (track == null || track.Count == 0)
            return (fallback * factor).ToString(CultureInfo.InvariantCulture);
        double time = Frame / Fps - Rows[selection].Start;
        // Do not approximate the engine's interpolation in the inspector.
        var k = track.Count == 1 ? track[0] : track.FirstOrDefault(p => Math.Abs(Seconds(p!["time"]!) - time) < 1e-6);
        return k == null ? "" : (double.Parse(k["value"]!.ToString(), CultureInfo.InvariantCulture) * factor).ToString("G12", CultureInfo.InvariantCulture);
    }
    private void Fields()
    {
        LayerName = HasLayer ? Rows[selection].Name : "";
        Caption = IsText ? Selected!["source"]!["text"]!["text"]!.ToString() : "";
        X = Scalar("x", 0);
        Y = Scalar("y", 0);
        Angle = Scalar("rotation", 0);
        Opacity = Scalar("opacity", 1, 100);
        Stack = Selected?["effects"]?.AsArray().Select((e, i) =>
        {
            var inputs = e!["params"]?.AsObject()
                .Select(pair => new EffectInput(i, pair.Key, pair.Value!.ToString())).ToArray() ?? [];
            return new EffectRow(i, e["type_id"]!.ToString().Split('.').Last(),
                e["enabled"]?.GetValue<bool>() ?? true, inputs);
        }).ToArray() ?? [];
        Notify(nameof(HasLayer), nameof(IsVector), nameof(IsText), nameof(IsMedia), nameof(LayerName), nameof(Caption),
               nameof(X), nameof(Y), nameof(Angle), nameof(Opacity), nameof(Stack));
    }
    public string Json => doc.ToJsonString();
    public byte[] Bindings => JsonSerializer.SerializeToUtf8Bytes(files);
    public static CompositionPlayer Player(string json, byte[] bindings)
    {
        using var scene = Composition.Load(Encoding.UTF8.GetBytes(json));
        return scene.CreatePlayer(bindings, 128);
    }
    public string ImportReport { get; private set; } = "";
    public bool HasReport => ImportReport.Length > 0;

    public void Open(byte[] bytes, string name, bool aep)
    {
        var list = new List<(string, JsonObject, double)>();
        string message = "Opened " + name;
        string warnings = "";
        var assets = new Dictionary<string, string>();
        if (aep)
        {
            var report = JsonNode.Parse(Composition.ImportAep(bytes))!;
            foreach (var c in report["compositions"]!.AsArray())
            {
                double f = c!["fps"]?.GetValue<double>() ?? 30;
                list.Add(($"{c["name"]}  ·  #{c["id"]}", c["document"]!.DeepClone().AsObject(), f is >= 1 and <= 240 ? f : 30));
            }
            foreach (var a in report["assets"]!.AsArray())
                assets[a!["binding"]!.ToString()] = (a["path_hint"] ?? a["name"])?.ToString() ?? "";
            warnings = string.Join("\n\n", report["warnings"]!.AsArray().Select(w => w!.ToString()));
            message = $"{list.Count} compositions · {report["warnings"]!.AsArray().Count} import warnings · Relink media manually";
        }
        else
            list.Add((name, JsonNode.Parse(bytes)!.AsObject(), 30));
        if (list.Count == 0)
            throw new InvalidDataException("No supported composition");
        using var check = Composition.Load(Encoding.UTF8.GetBytes(list[0].Item2.ToJsonString()));
        ImportReport = warnings;
        Notify(nameof(ImportReport), nameof(HasReport));
        baselines.Clear();
        dirty.Clear();
        ProjectPath = null;
        projectChanged = false;
        hints.Clear();
        foreach (var (key, value) in assets)
            hints[key] = value;
        files.Clear();
        scenes.Clear();
        scenes.AddRange(list);
        sceneIndex = -1;
        SceneIndex = 0;
        Notify(nameof(SceneNames), nameof(MultipleScenes), nameof(SceneIndex));
        Status = message;
    }
    public void Edit(Action<JsonArray> change, int? select = null)
    {
        var next = doc.DeepClone().AsObject();
        change(next["root"]!["layers"]!.AsArray());
        using var check = Composition.Load(Encoding.UTF8.GetBytes(next.ToJsonString()));
        var previous = Json;
        baselines.TryAdd(sceneIndex, previous);
        undo.Push((previous, selection));
        redo.Clear();
        doc = next;
        selection = select ?? selection;
        Reload();
    }
    public void History(bool back)
    {
        var (src, dst) = back ? (undo, redo) : (redo, undo);
        if (!src.TryPop(out var previous))
            return;
        dst.Push((Json, selection));
        doc = JsonNode.Parse(previous.Json)!.AsObject();
        selection = previous.Selected;
        Reload();
    }
    public int Index => Layers.Count - 1 - Selection;
    public ulong NextId => Layers.Select(l => l!["id"]!.GetValue<ulong>()).DefaultIfEmpty().Max() + 1;
    public void Bind(string id, string path)
    {
        files[id] = path;
        projectChanged = true;
        Reload();
    }
    public void Add(JsonObject item) => Edit(ls => ls.Add(item), 0);
    internal static (int, int) Time(double seconds)
    {
        int scale = 1000000;
        while (scale > 1 && Math.Abs(seconds) * scale > int.MaxValue)
            scale /= 10;
        return (checked((int)Math.Round(seconds * scale)), scale);
    }
    public void SetInput(EffectInput input)
    {
        double value = double.Parse(input.Value, CultureInfo.InvariantCulture);
        if (!double.IsFinite(value))
            throw new InvalidDataException("A finite value is required");
        Edit(ls => ls[Index]!["effects"]![input.Effect]!["params"]![input.Key] = value);
    }

    public void Apply()
    {
        var local = Frame / Fps - Rows[selection].Start;
        Edit(ls =>
        {
            var l = ls[Index]!;
            l["name"] = LayerName;
            if (IsText)
                l["source"]!["text"]!["text"] = Caption;
            foreach (var (key, text, factor) in new[] { ("x", X, 1), ("y", Y, 1), ("rotation", Angle, 1), ("opacity", Opacity, 100) })
            {
                if (string.IsNullOrWhiteSpace(text))
                    continue;
                var value = double.Parse(text, CultureInfo.InvariantCulture) / factor;
                var curves = l["curves"] ??= new JsonObject();
                var keys = (curves[key] ??= new JsonArray()).AsArray();
                var existing = keys.FirstOrDefault(k => Math.Abs(Seconds(k!["time"]!) - local) < 1e-6);
                if (existing != null)
                    existing["value"] = value;
                else
                {
                    int i = 0;
                    while (i < keys.Count && Seconds(keys[i]!["time"]!) < local)
                        i++;
                    keys.Insert(i, Demo.Object(new
                    {
                        time = new[] { Time(local).Item1, Time(local).Item2 },
                        value
                    }));
                }
            }
        });
    }
}
