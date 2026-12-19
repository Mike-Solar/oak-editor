using Avalonia.Controls;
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
        sendQuestion = ActionButton(Labels.Ask, () => _ = AskAssistant());
        return new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Content = new StackPanel
            {
                Margin = new Avalonia.Thickness(12), Spacing = 10,
                Children = { target, question, shareProject, shareMedia, sendQuestion, answer }
            }
        };
    }

    private async Task AskAssistant()
    {
        if (assistantCancel != null) { assistantCancel.Cancel(); return; }
        if (string.IsNullOrWhiteSpace(question.Text)) { question.Focus(); return; }
        using var stop = new CancellationTokenSource();
        assistantCancel = stop;
        bool overview = shareProject.IsChecked == true, media = shareMedia.IsChecked == true;
        shareProject.IsChecked = shareMedia.IsChecked = false;
        shareProject.IsEnabled = shareMedia.IsEnabled = question.IsEnabled = false;
        sendQuestion.Content = Labels.AiCancel;
        answer.Text = Labels.AiBusy;
        try
        {
            using var service = new Assistant(assistantSetting, assistantTransport());
            if (service.Endpoint.AbsoluteUri != assistantEndpoint?.AbsoluteUri) throw new ArgumentException("Endpoint changed");
            var text = await service.AskAsync(question.Text, overview, media, document.AssistantRead, stop.Token);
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
                shareProject.IsEnabled = shareMedia.IsEnabled = question.IsEnabled = true;
            }
        }
    }
}
