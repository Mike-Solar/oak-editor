namespace Oak.Application;

public sealed record EditorOptions(string? ReadManifest, string[] Remaining, bool AllowEdits = false, bool SdrPreview = false)
{
    public static EditorOptions Parse(string[] args)
    {
        string? manifest = null;
        bool edits = false, sdr = false;
        var remaining = new List<string>();
        for (int i = 0; i < args.Length; i++)
        {
            if (args[i] == "--sdr-preview")
            {
                sdr = true;
                continue;
            }
            if (args[i] is not ("--opp-read" or "--opp-edit"))
            {
                remaining.Add(args[i]);
                continue;
            }
            edits = args[i] == "--opp-edit";
            if (manifest != null || ++i >= args.Length || string.IsNullOrWhiteSpace(args[i]) ||
                args[i].StartsWith("--", StringComparison.Ordinal))
                throw new ArgumentException("Expected --opp-read or --opp-edit <plugin.toml> once");
            manifest = Path.GetFullPath(args[i]);
        }
        return new(manifest, remaining.ToArray(), edits, sdr);
    }
}
