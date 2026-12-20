using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly IBrush assistantPanelBrush = new SolidColorBrush(Color.Parse("#FF15181D"));
    private static readonly IBrush assistantBubbleBrush = new SolidColorBrush(Color.Parse("#FF1D2128"));
    private static readonly IBrush userBubbleBrush = new SolidColorBrush(Color.Parse("#FF23303C"));
    private static readonly IBrush assistantBorderBrush = new SolidColorBrush(Color.Parse("#FF303641"));
    private static readonly IBrush userBorderBrush = new SolidColorBrush(Color.Parse("#FF34485A"));
    private static readonly IBrush assistantTextBrush = new SolidColorBrush(Color.Parse("#FFE8EBF0"));
    private static readonly IBrush assistantMutedBrush = new SolidColorBrush(Color.Parse("#FF96A0AE"));
    private static readonly IBrush assistantAccentBrush = new SolidColorBrush(Color.Parse("#FF83A9CA"));
    private static readonly IBrush suggestionBrush = new SolidColorBrush(Color.Parse("#FF282720"));
    private static readonly IBrush suggestionBorderBrush = new SolidColorBrush(Color.Parse("#FF514C39"));

    private readonly TextBox question = new()
    {
        PlaceholderText = Labels.AiPrompt, AcceptsReturn = true, MaxLength = 8192,
        TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 144,
        Background = Brushes.Transparent, BorderThickness = new Thickness(0),
        Padding = new Thickness(10, 8), MinWidth = 0
    };
    private SelectableTextBlock answer = new() { TextWrapping = TextWrapping.Wrap };
    private readonly CheckBox shareProject = new()
    {
        Content = new TextBlock { Text = Labels.AiProject, TextWrapping = TextWrapping.Wrap }, IsChecked = false
    };
    private readonly CheckBox shareMedia = new()
    {
        Content = new TextBlock { Text = Labels.AiMedia, TextWrapping = TextWrapping.Wrap }, IsChecked = false
    };
    private readonly CheckBox shareNodes = new()
    {
        Content = new TextBlock
        {
            Text = Labels.Translate("avalonia.AiNodes",
                Local("本次允许发送内置节点和 OpenFX 插件清单", "Share built-in node and OpenFX plugin lists for this question")),
            TextWrapping = TextWrapping.Wrap
        },
        IsChecked = false
    };
    private readonly CheckBox allowEdit = new()
    {
        Content = new TextBlock { Text = Labels.AiEdits, TextWrapping = TextWrapping.Wrap },
        IsEnabled = false, IsChecked = false
    };
    private readonly StackPanel suggestion = new() { Spacing = 6 };
    private readonly StackPanel conversation = new() { Spacing = 10, Margin = new Thickness(2, 4, 8, 4) };
    private readonly ScrollViewer conversationScroll = new()
    {
        HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility = ScrollBarVisibility.Auto
    };
    private Button sendQuestion = null!;
    private Button clearChat = null!;
    private ToggleButton contextToggle = null!;
    private StackPanel contextOptions = null!;
    private Control assistantEmpty = null!;
    private Control? assistantPanel;
    private CancellationTokenSource? assistantCancel;
    private Func<string, string?> assistantSetting = Environment.GetEnvironmentVariable;
    private Func<HttpMessageHandler?> assistantTransport = () => null;
    private Uri? assistantEndpoint;

    private Control BuildAssistant()
    {
        if (assistantPanel != null) return assistantPanel;

        var target = new TextBlock
        {
            FontSize = 11, Foreground = assistantMutedBrush, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0)
        };
        try
        {
            assistantEndpoint = Assistant.ResolveEndpoint(assistantSetting("OAK_AI_BASE_URL"));
            target.Text = $"{Local("服务", "Service")} · {AssistantServiceIdentity(assistantEndpoint)}";
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { target.Text = Labels.AiConfig; }

        clearChat = ActionButton(Local("清空", "Clear"), ClearAssistantChat);
        clearChat.FontSize = 11;
        clearChat.Padding = new Thickness(9, 4);
        clearChat.MinHeight = 28;
        clearChat.Foreground = assistantMutedBrush;
        clearChat.Background = Brushes.Transparent;
        clearChat.BorderBrush = assistantBorderBrush;
        clearChat.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(clearChat, Local("清空对话", "Clear chat"));
        ToolTip.SetTip(clearChat, Local("清空对话", "Clear chat"));

        var header = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"),
            Margin = new Thickness(12, 10)
        };
        header.Children.Add(new TextBlock
        {
            Text = "Oak AI", FontSize = 13, FontWeight = FontWeight.SemiBold,
            Foreground = assistantTextBrush, VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(target, 1);
        header.Children.Add(target);
        Grid.SetColumn(clearChat, 2);
        header.Children.Add(clearChat);

        conversationScroll.Content = conversation;
        AutomationProperties.SetName(conversationScroll, Local("对话历史", "Conversation history"));
        assistantEmpty = new StackPanel
        {
            Orientation = Orientation.Vertical, Spacing = 6, Margin = new Thickness(24),
            HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            Children =
            {
                new TextBlock
                {
                    Text = Local("有什么可以帮你？", "How can I help?"), FontSize = 16,
                    FontWeight = FontWeight.SemiBold, Foreground = assistantTextBrush,
                    TextAlignment = TextAlignment.Center
                },
                new TextBlock
                {
                    Text = Local("询问剪辑、素材或节点", "Ask about edits, media or nodes"),
                    FontSize = 12, Foreground = assistantMutedBrush, TextWrapping = TextWrapping.Wrap,
                    TextAlignment = TextAlignment.Center, MaxWidth = 300
                }
            }
        };
        var history = new Grid { Margin = new Thickness(12, 0) };
        history.Children.Add(conversationScroll);
        history.Children.Add(assistantEmpty);

        var suggestionCard = new Border
        {
            Child = suggestion, Margin = new Thickness(12, 8, 12, 0), Padding = new Thickness(10),
            Background = suggestionBrush, BorderBrush = suggestionBorderBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(7),
            IsVisible = suggestion.Children.Count != 0
        };
        suggestion.Children.CollectionChanged += (_, _) => suggestionCard.IsVisible = suggestion.Children.Count != 0;

        contextOptions = new StackPanel
        {
            Spacing = 7, Margin = new Thickness(8, 2, 0, 2), IsVisible = false,
            Children = { shareProject, shareMedia, shareNodes, allowEdit }
        };
        contextToggle = new ToggleButton
        {
            IsChecked = false, FontSize = 11, Foreground = assistantMutedBrush,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 3), HorizontalContentAlignment = HorizontalAlignment.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        contextToggle.Click += (_, _) =>
        {
            contextOptions.IsVisible = contextToggle.IsChecked == true;
            UpdateAssistantContextSummary();
        };
        shareProject.IsCheckedChanged += (_, _) =>
        {
            allowEdit.IsEnabled = shareProject.IsChecked == true;
            if (!allowEdit.IsEnabled) allowEdit.IsChecked = false;
            UpdateAssistantContextSummary();
        };
        shareMedia.IsCheckedChanged += (_, _) => UpdateAssistantContextSummary();
        shareNodes.IsCheckedChanged += (_, _) => UpdateAssistantContextSummary();
        allowEdit.IsCheckedChanged += (_, _) => UpdateAssistantContextSummary();
        UpdateAssistantContextSummary();
        var context = new StackPanel
        {
            Spacing = 5, Margin = new Thickness(12, 7, 12, 0),
            Children = { contextToggle, contextOptions }
        };

        question.AddHandler(InputElement.KeyDownEvent, OnAssistantQuestionKeyDown, RoutingStrategies.Tunnel);
        AutomationProperties.SetName(question, Labels.AiPrompt);
        sendQuestion = ActionButton(Labels.Ask, () => _ = AskAssistant());
        sendQuestion.MinWidth = 68;
        sendQuestion.MinHeight = 36;
        sendQuestion.Margin = new Thickness(8, 0, 0, 0);
        sendQuestion.Padding = new Thickness(12, 6);
        sendQuestion.VerticalAlignment = VerticalAlignment.Bottom;
        sendQuestion.Background = new SolidColorBrush(Color.Parse("#FF36536B"));
        sendQuestion.BorderBrush = userBorderBrush;
        sendQuestion.Foreground = assistantTextBrush;
        UpdateAssistantSendButton(false);

        var composerBox = new Border
        {
            Child = question, Background = new SolidColorBrush(Color.Parse("#FF111419")),
            BorderBrush = assistantBorderBrush, BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8)
        };
        var composer = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("*,Auto"),
            Margin = new Thickness(12, 8, 12, 12)
        };
        composer.Children.Add(composerBox);
        Grid.SetColumn(sendQuestion, 1);
        composer.Children.Add(sendQuestion);

        var layout = new Grid
        {
            Background = assistantPanelBrush,
            RowDefinitions = new RowDefinitions("Auto,*,Auto,Auto,Auto")
        };
        layout.Children.Add(header);
        Grid.SetRow(history, 1);
        layout.Children.Add(history);
        Grid.SetRow(suggestionCard, 2);
        layout.Children.Add(suggestionCard);
        Grid.SetRow(context, 3);
        layout.Children.Add(context);
        Grid.SetRow(composer, 4);
        layout.Children.Add(composer);
        assistantPanel = layout;
        UpdateAssistantEmptyState();
        return layout;
    }

    private static string AssistantServiceIdentity(Uri endpoint)
    {
        string host = endpoint.IdnHost.Contains(':') ? $"[{endpoint.IdnHost}]" : endpoint.IdnHost;
        return endpoint.IsDefaultPort ? host : $"{host}:{endpoint.Port}";
    }

    private static SelectableTextBlock AssistantMessageText(string? text = null) => new()
    {
        Text = text, TextWrapping = TextWrapping.Wrap, Foreground = assistantTextBrush,
        FontSize = 12, LineHeight = 19
    };

    private Border AssistantBubble(bool user, Control body)
    {
        var card = new StackPanel
        {
            Spacing = 5,
            Children =
            {
                new TextBlock
                {
                    Text = user ? Local("你", "You") : "Oak AI", FontSize = 10,
                    FontWeight = FontWeight.SemiBold,
                    Foreground = user ? assistantAccentBrush : assistantMutedBrush
                },
                body
            }
        };
        return new Border
        {
            Child = card, MaxWidth = 680, Padding = new Thickness(10, 8),
            Margin = user ? new Thickness(30, 0, 0, 0) : new Thickness(0, 0, 30, 0),
            Background = user ? userBubbleBrush : assistantBubbleBrush,
            BorderBrush = user ? userBorderBrush : assistantBorderBrush,
            BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
    }

    private void AppendAssistantExchange(string prompt)
    {
        conversation.Children.Add(AssistantBubble(true, AssistantMessageText(prompt)));
        answer = AssistantMessageText(Labels.AiBusy);
        conversation.Children.Add(AssistantBubble(false, answer));
        UpdateAssistantEmptyState();
        ScrollAssistantToEnd();
    }

    private void UpdateAssistantEmptyState()
    {
        bool empty = conversation.Children.Count == 0;
        assistantEmpty.IsVisible = empty;
        conversationScroll.IsVisible = !empty;
        clearChat.IsEnabled = !empty && assistantCancel == null;
    }

    private void ScrollAssistantToEnd()
    {
        Dispatcher.UIThread.Post(() =>
        {
            if (!windowClosed && conversation.Children.Count != 0) conversationScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private string AssistantContextSummary()
    {
        var selected = new List<string>();
        if (shareProject.IsChecked == true) selected.Add(Local("工程", "Project"));
        if (shareMedia.IsChecked == true) selected.Add(Local("素材", "Media"));
        if (shareNodes.IsChecked == true) selected.Add(Local("节点", "Nodes"));
        if (allowEdit.IsChecked == true) selected.Add(Local("剪辑建议", "Edit suggestion"));
        return selected.Count == 0 ? Local("关闭", "Off") : string.Join(" · ", selected);
    }

    private void UpdateAssistantContextSummary()
    {
        string label = Local("本次请求上下文", "Context for this request");
        string summary = AssistantContextSummary();
        contextToggle.Content = $"{(contextOptions.IsVisible ? "▾" : "▸")} {label} · {summary}";
        AutomationProperties.SetName(contextToggle, $"{label}: {summary}");
        ToolTip.SetTip(contextToggle, contextToggle.Content);
    }

    private void UpdateAssistantSendButton(bool busy)
    {
        string label = busy ? Labels.AiCancel : Labels.Ask;
        sendQuestion.Content = label;
        AutomationProperties.SetName(sendQuestion, label);
        ToolTip.SetTip(sendQuestion, busy ? Labels.AiCancel : Local("发送（Enter）", "Send (Enter)"));
    }

    private void OnAssistantQuestionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || e.Handled || e.Key != Key.Enter || e.KeyModifiers != KeyModifiers.None) return;
        e.Handled = true;
        if (assistantCancel == null) _ = AskAssistant();
    }

    private void ClearAssistantChat()
    {
        if (assistantCancel != null) return;
        conversation.Children.Clear();
        suggestion.Children.Clear();
        answer = AssistantMessageText();
        UpdateAssistantEmptyState();
        question.Focus();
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
            TextWrapping = TextWrapping.Wrap, Foreground = assistantTextBrush
        });
        var apply = ActionButton(Labels.AiApply, () =>
        {
            suggestion.Children.Clear();
            if (!Current()) { status.Text = Labels.AiStale; return; }
            Change(() => document.ApplyProposal(plan, revision));
        });
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(apply);
        var reject = ActionButton(Labels.AiReject, suggestion.Children.Clear);
        reject.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(reject);
    }

    private async Task AskAssistant()
    {
        if (assistantCancel != null) { assistantCancel.Cancel(); return; }
        if (string.IsNullOrWhiteSpace(question.Text)) { question.Focus(); return; }
        string prompt = question.Text;
        bool overview = shareProject.IsChecked == true, media = shareMedia.IsChecked == true, nodes = shareNodes.IsChecked == true;
        bool propose = overview && allowEdit.IsChecked == true;
        using var stop = new CancellationTokenSource();
        assistantCancel = stop;
        suggestion.Children.Clear();
        AppendAssistantExchange(prompt);
        question.Text = string.Empty;
        question.Focus();
        shareProject.IsChecked = shareMedia.IsChecked = shareNodes.IsChecked = false;
        shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = false;
        UpdateAssistantSendButton(true);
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
            var text = await service.AskAsync(prompt, overview, media, document.AssistantRead, stop.Token, resolve, nodes);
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
                UpdateAssistantSendButton(false);
                shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = question.IsEnabled = true;
                UpdateAssistantEmptyState();
                UpdateAssistantContextSummary();
                ScrollAssistantToEnd();
            }
        }
    }
}
