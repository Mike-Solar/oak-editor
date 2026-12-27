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

public record DialogModel(string Title,string Accept,string Cancel);
public sealed record ExportModel(string Title,string Accept,string Cancel,string Queue) : DialogModel(Title,Accept,Cancel);
public sealed record PreferencesModel(string Title,string Accept,string Cancel,string General,string Proxy,
    string Language,string[] Languages,string Restart,string Directory,string GridLabel,string UpdatesLabel)
    : DialogModel(Title,Accept,Cancel)
{
    public int SelectedLanguage {get;set;}
    public bool GridEnabled {get;set;}
    public bool UpdateEnabled {get;set;}
}
public sealed record ParameterModel(string Key);

public sealed partial class ProjectPropertiesView : Window
{
    public ProjectPropertiesView() => InitializeComponent();
}

public sealed partial class PreferencesView : Window
{
    public PreferencesView() => InitializeComponent();
}

public sealed partial class SequenceExportView : Window
{
    public SequenceExportView() => InitializeComponent();
}

public sealed partial class ParameterTemplates : ResourceDictionary
{
    public ParameterTemplates() => Avalonia.Markup.Xaml.AvaloniaXamlLoader.Load(this);
}

public sealed partial class EditorMenu : Menu
{
    public EditorMenu() => InitializeComponent();
}
