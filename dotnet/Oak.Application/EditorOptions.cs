namespace Oak.Application;

public sealed record EditorOptions(string? ReadManifest, string[] Remaining)
{
    public static EditorOptions Parse(string[] args)
    {
        string? manifest = null;
        var remaining = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] != "--opp-read")
            {
                remaining.Add(args[i]);
                continue;
            }
            if (manifest != null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Expected --opp-read <plugin.toml> once");
            manifest = Path.GetFullPath(args[i]);
        }
        return new(manifest, remaining.ToArray());
    }
}
