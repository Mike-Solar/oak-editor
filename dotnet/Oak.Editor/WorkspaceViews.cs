using Avalonia.Controls;
using Avalonia.Media;
namespace Oak.Views;

public sealed record MediaPanelModel(string SearchHint)
{
    public string? Query { get; set; }
}

public sealed record AssistantModel(string ModelLabel, string Prompt, IBrush TextBrush, IBrush MutedBrush,
    IBrush ComposerBrush, IBrush BorderBrush)
{
    public string? Question { get; set; }
}

public sealed partial class Shell : DockPanel
{
    public Shell() => InitializeComponent();
}

public sealed partial class DockLayout : Grid
{
    public DockLayout() => InitializeComponent();
}

public sealed partial class MediaPanel : DockPanel
{
    public MediaPanel() => InitializeComponent();
}

public sealed partial class AssistantView : Grid
{
    public AssistantView() => InitializeComponent();
}
