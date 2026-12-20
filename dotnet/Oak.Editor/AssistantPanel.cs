using Avalonia.Controls;
using Quercus;
using Avalonia.Controls.Primitives;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    private readonly TextBox question = new()
    {
        PlaceholderText = Labels.AiPrompt, AcceptsReturn = true, MaxLength = 8192,
        TextWrapping = TextWrapping.Wrap, MinHeight = 84, MaxHeight = 180
    };
    private readonly SelectableTextBlock answer = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox shareProject = new() { Content = new TextBlock { Text = Labels.AiProject, TextWrapping = TextWrapping.Wrap } };
    private readonly CheckBox shareMedia = new() { Content = new TextBlock { Text = Labels.AiMedia, TextWrapping = TextWrapping.Wrap } };
    private readonly CheckBox shareNodes = new() { Content = new TextBlock { Text = Labels.Translate("avalonia.AiNodes",
        Local("本次允许发送内置节点和 OpenFX 插件清单", "Share built-in node and OpenFX plugin lists for this question")),
        TextWrapping = TextWrapping.Wrap } };
    private readonly CheckBox allowEdit = new() { Content = new TextBlock { Text = Labels.AiEdits, TextWrapping = TextWrapping.Wrap }, IsEnabled = false };
    private readonly StackPanel suggestion = new() { Spacing = 6 };
    private Button sendQuestion = null!;
    private CancellationTokenSource? assistantCancel;
    private Func<string, string?> assistantSetting = Environment.GetEnvironmentVariable;
    private Func<HttpMessageHandler?> assistantTransport = () => null;
    private Uri? assistantEndpoint;

    private Control BuildAssistant()
    {
        var target = new TextBlock { TextWrapping = TextWrapping.Wrap };
        try
        {
            assistantEndpoint = Assistant.ResolveEndpoint(assistantSetting("OAK_AI_BASE_URL"));
            target.Text = assistantEndpoint.AbsoluteUri;
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { target.Text = Labels.AiConfig; }
        shareProject.IsCheckedChanged += (_, _) =>
        {
            allowEdit.IsEnabled = shareProject.IsChecked == true;
            if (!allowEdit.IsEnabled) allowEdit.IsChecked = false;
        };
        sendQuestion = ActionButton(Labels.Ask, () => _ = AskAssistant());
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(12), Spacing = 10,
                Children = { target, question, shareProject, shareMedia, shareNodes, allowEdit, sendQuestion, suggestion, answer }
            }
        };
    }

    private void ShowSuggestion(EditProposal plan, long revision, long selectionAtSend)
    {
        bool Current() => selectionAtSend == selectionRevision && selected?.Id == plan.Sequence.Id && document.Revision == revision;
        if (!Current()) { status.Text = Labels.AiStale; return; }
        string track = (plan.Media == TrackMedia.Video ? "V" : "A") + (plan.Index + 1);
        string action = plan.Clip == null ? Labels.AiAppend : $"#{plan.Clip} · {Labels.AiCut} {plan.Frame}";
        if (plan.MarkerName is string name)
        {
            track = Local("添加标记，帧号", "Add marker at frame") + $" {plan.Frame}";
            action = name;
        }
        suggestion.Children.Add(new TextBlock
        {
            Text = $"{Labels.AiPending}\n{plan.Sequence.Name} · {track} · {action}",
            TextWrapping = TextWrapping.Wrap
        });
        suggestion.Children.Add(ActionButton(Labels.AiApply, () =>
        {
            suggestion.Children.Clear();
            if (!Current()) { status.Text = Labels.AiStale; return; }
            Change(() => document.ApplyProposal(plan, revision));
        }));
        suggestion.Children.Add(ActionButton(Labels.AiReject, suggestion.Children.Clear));
    }

    private async Task AskAssistant()
    {
        if (assistantCancel != null) { assistantCancel.Cancel(); return; }
        if (string.IsNullOrWhiteSpace(question.Text)) { question.Focus(); return; }
        using var stop = new CancellationTokenSource();
        assistantCancel = stop;
        bool overview = shareProject.IsChecked == true, media = shareMedia.IsChecked == true, nodes = shareNodes.IsChecked == true;
        suggestion.Children.Clear();
        bool propose = overview && allowEdit.IsChecked == true;
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = false;
        shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = question.IsEnabled = false;
        sendQuestion.Content = Labels.AiCancel;
        answer.Text = Labels.AiBusy;
        try
        {
            using var service = new Assistant(assistantSetting, assistantTransport());
            if (service.Endpoint.AbsoluteUri != assistantEndpoint?.AbsoluteUri) throw new ArgumentException("Endpoint changed");
            long revision = document.Revision, selectionAtSend = selectionRevision;
            EditProposal? plan = null;
            Action<string, System.Text.Json.Nodes.JsonObject>? resolve = null;
            if (propose)
            {
                if (selected is not Sequence seq) { answer.Text = Labels.Select; return; }
                EnsureApplied();
                var tracks = document.Tracks(seq.Id);
                resolve = (name, args) => plan = EditProposal.Resolve(seq, tracks, name, args);
            }
            var text = await service.AskAsync(question.Text, overview, media, document.AssistantRead, stop.Token, resolve, nodes);
            if (!windowClosed && !stop.IsCancellationRequested && plan != null)
                ShowSuggestion(plan, revision, selectionAtSend);
            if (!windowClosed) answer.Text = stop.IsCancellationRequested ? Labels.Cancelled : text;
        }
        catch (OperationCanceledException) { if (!windowClosed) answer.Text = stop.IsCancellationRequested ? Labels.Cancelled : Labels.AiFailed; }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            if (!windowClosed) answer.Text = Labels.AiConfig;
        }
        catch (Exception) { if (!windowClosed) answer.Text = Labels.AiFailed; }
        finally
        {
            assistantCancel = null;
            if (!windowClosed)
            {
                sendQuestion.Content = Labels.Ask;
                shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = question.IsEnabled = true;
            }
        }
    }
}
