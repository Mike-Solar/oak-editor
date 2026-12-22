using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static readonly List<(SolidColorBrush Brush, Color Dark, Color Light)> assistantBrushes = [];
    private static readonly SolidColorBrush assistantPanelBrush = AssistantBrush("#FF15181D", "#FFECECEC");
    private static readonly SolidColorBrush assistantBubbleBrush = AssistantBrush("#FF1D2128", "#FFFFFFFF");
    private static readonly SolidColorBrush userBubbleBrush = AssistantBrush("#FF23303C", "#FFDCEAF7");
    private static readonly SolidColorBrush assistantBorderBrush = AssistantBrush("#FF303641", "#FFC4CBD4");
    private static readonly SolidColorBrush userBorderBrush = AssistantBrush("#FF34485A", "#FF8FAEC7");
    private static readonly SolidColorBrush assistantTextBrush = AssistantBrush("#FFE8EBF0", "#FF1D232B");
    private static readonly SolidColorBrush assistantMutedBrush = AssistantBrush("#FF96A0AE", "#FF4F5B67");
    private static readonly SolidColorBrush assistantAccentBrush = AssistantBrush("#FF83A9CA", "#FF175CA3");
    private static readonly SolidColorBrush assistantErrorBrush = AssistantBrush("#FFE57373", "#FFB42318");
    private static readonly SolidColorBrush suggestionBrush = AssistantBrush("#FF282720", "#FFFFF4D6");
    private static readonly SolidColorBrush suggestionBorderBrush = AssistantBrush("#FF514C39", "#FFB89A4A");
    private static readonly SolidColorBrush assistantSendBrush = AssistantBrush("#FF36536B", "#FF4A90D9");
    private static readonly SolidColorBrush assistantComposerBrush = AssistantBrush("#FF111419", "#FFFFFFFF");

    private static SolidColorBrush AssistantBrush(string dark, string light)
    {
        var brush = new SolidColorBrush(Color.Parse(dark));
        assistantBrushes.Add((brush, Color.Parse(dark), Color.Parse(light)));
        return brush;
    }

    private static void ApplyAssistantTheme(bool light)
    {
        foreach (var entry in assistantBrushes) entry.Brush.Color = light ? entry.Light : entry.Dark;
    }

    private readonly TextBox question = new()
    {
        PlaceholderText = Labels.AiPrompt, AcceptsReturn = true, MaxLength = 8192,
        TextWrapping = TextWrapping.Wrap, MinHeight = 64, MaxHeight = 144,
        Background = Brushes.Transparent, Foreground = assistantTextBrush, BorderThickness = new Thickness(0),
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
                Local("允许发送内置节点和 OpenFX 插件清单", "Share built-in node and OpenFX plugin lists")),
            TextWrapping = TextWrapping.Wrap
        },
        IsChecked = false
    };
    private readonly CheckBox shareAnyFrame = new()
    {
        Content = new TextBlock
        {
            Text = Local("始终允许 AI 请求素材和序列的任意帧",
                "Always allow AI requests for any media or sequence frame"),
            TextWrapping = TextWrapping.Wrap
        },
        IsChecked = false
    };
    // These preferences belong to the configured endpoint.
    private readonly CheckBox shareSpeech = new()
    {
        Content = new TextBlock { Text = Local("允许 AI 检索所有素材和序列的台词及静音区间（仅发送文本和时间）",
            "Allow transcript and silence searches across all media and sequences (text and timing only)"),
            TextWrapping = TextWrapping.Wrap }
    };
    private readonly CheckBox autoEdit = new()
    {
        Content = new TextBlock { Text = Local("自主剪辑 · 允许查看全部已导入素材和任意帧，直接修改当前序列",
            "Autonomous edit · inspect all imported media and any frame, edit the current sequence"), TextWrapping = TextWrapping.Wrap },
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
    // Sticky bottom: follows streamed growth only while the user has not scrolled away.
    private bool assistantFollow = true;
    private bool assistantScrollPending;
    private Button sendQuestion = null!;
    private Button clearChat = null!;
    private Button retryAssistant = null!;
    private ToggleButton contextToggle = null!;
    private StackPanel contextOptions = null!;
    private Control assistantEmpty = null!;
    private ScrollViewer assistantEmptyScroll = null!;
    private TextBlock assistantStrip = null!;
    private Control? assistantPanel;
    private TextBlock assistantTarget = null!;
    private ComboBox assistantModelChoices = null!;
    private bool assistantModelsRefreshing;
    private readonly List<string> assistantScannedModels = [];
    private string? assistantDisplayedEndpoint;
    private string? assistantSessionModel;
    private AiSettings? assistantSessionSettings;
    private CancellationTokenSource? assistantCancel;
    private Func<string, string?> assistantSetting = Environment.GetEnvironmentVariable;
    private Func<HttpMessageHandler?> assistantTransport = () => null;
    private AssistantFailure? assistantFailure;
    private string? assistantLastPrompt;
    private string? assistantQueuedPrompt;
    private (AssistantGrants Grants, string? Endpoint, long Position, long Selection) queuedContext;
    private bool assistantQueuedReplaced;
    private long assistantRunGeneration;
    private static string AiSettingsFile => AiSettingsStore.DefaultFile;

    private AiSettings ReadAssistantSettings()
    {
        if (assistantSessionSettings != null) return assistantSessionSettings;
        return App.Smoke ? AiSettings.FromEnvironment(assistantSetting) :
            AiSettingsStore.Resolve(AiSettingsFile, assistantSetting);
    }

    private Control BuildAssistant()
    {
        if (assistantPanel != null) return assistantPanel;

        assistantTarget = new TextBlock
        {
            FontSize = 11, Foreground = assistantMutedBrush, TextWrapping = TextWrapping.Wrap,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0)
        };
        var target = assistantTarget;

        chatHistory = ActionButton(Local("历史", "History"), ShowChatHistory);
        chatHistory.FontSize = 11;
        chatHistory.Padding = new Thickness(9, 4);
        ToolTip.SetTip(chatHistory, Local("历史会话（保存在本机）", "Chat history (saved locally)"));
        clearChat = ActionButton(Local("新会话", "New chat"), () =>
        {
            ClearAssistantChat();
            newChatScope = ChatScope();
        });
        clearChat.FontSize = 11;
        clearChat.Padding = new Thickness(9, 4);
        clearChat.MinHeight = 28;
        clearChat.Foreground = assistantMutedBrush;
        clearChat.Background = Brushes.Transparent;
        clearChat.BorderBrush = assistantBorderBrush;
        clearChat.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(clearChat, Local("开始新会话", "Start a new chat"));
        ToolTip.SetTip(clearChat, Local("开始新会话", "Start a new chat"));

        retryAssistant = ActionButton(Labels.AiRetry, RetryAssistantLast);
        retryAssistant.FontSize = 11;
        retryAssistant.Padding = new Thickness(9, 4);
        retryAssistant.MinHeight = 28;
        retryAssistant.Foreground = assistantTextBrush;
        retryAssistant.Background = Brushes.Transparent;
        retryAssistant.BorderBrush = assistantBorderBrush;
        retryAssistant.VerticalAlignment = VerticalAlignment.Center;
        retryAssistant.IsVisible = false;
        AutomationProperties.SetName(retryAssistant, Labels.AiRetry);
        ToolTip.SetTip(retryAssistant, Local("重新发送上一条消息", "Re-send the last message"));

        var actions = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Spacing = 6,
            VerticalAlignment = VerticalAlignment.Center,
            Children = { retryAssistant, chatHistory, clearChat }
        };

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
        Grid.SetColumn(actions, 2);
        header.Children.Add(actions);

        assistantStrip = new TextBlock
        {
            FontSize = 11,
            Foreground = assistantMutedBrush,
            TextWrapping = TextWrapping.Wrap,
            Margin = new Thickness(12, 0, 12, 4),
            IsVisible = false
        };
        AutomationProperties.SetName(assistantStrip, Local("助手状态", "Assistant status"));

        assistantModelChoices = new ComboBox
        {
            Tag = "assistant-models", MinWidth = 0, Margin = new Thickness(8, 0),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        string modelLabel = Local("模型", "Model");
        AutomationProperties.SetName(assistantModelChoices, modelLabel);
        ToolTip.SetTip(assistantModelChoices, Local("选择本次会话使用的模型；手动模型和扫描在偏好设置中提供。",
            "Choose a model for this session. Manual entry and scanning are available in Preferences."));
        assistantModelChoices.SelectionChanged += (_, _) =>
        {
            if (!assistantModelsRefreshing && assistantModelChoices.SelectedItem is string selected)
                assistantSessionModel = selected;
        };
        var configureAi = ActionButton(Local("AI 设置", "AI settings"), ShowAssistantSetup);
        configureAi.FontSize = 11;
        configureAi.Padding = new Thickness(9, 4);
        var modelBar = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*,Auto"), Margin = new Thickness(12, 0, 12, 4)
        };
        modelBar.Children.Add(new TextBlock
        {
            Text = modelLabel, FontSize = 11, Foreground = assistantMutedBrush,
            VerticalAlignment = VerticalAlignment.Center
        });
        Grid.SetColumn(assistantModelChoices, 1);
        modelBar.Children.Add(assistantModelChoices);
        Grid.SetColumn(configureAi, 2);
        modelBar.Children.Add(configureAi);

        var chooseGenerationDestination = ActionButton(Labels.Translate("ai.generation.destination.choose",
            Local("选择生成素材目录", "Choose generated media folder")), () => _ = ChooseGenerationDestination());
        chooseGenerationDestination.FontSize = 11;
        chooseGenerationDestination.Padding = new Thickness(9, 4);
        chooseGenerationDestination.HorizontalAlignment = HorizontalAlignment.Left;
        chooseGenerationDestination.VerticalAlignment = VerticalAlignment.Center;
        AutomationProperties.SetName(chooseGenerationDestination, chooseGenerationDestination.Content as string ?? "");
        ToolTip.SetTip(chooseGenerationDestination, Labels.Translate("ai.generation.destination.tooltip",
            Local("图片和视频共用此目录，并按项目保存。", "Images and videos share this folder, saved separately for each project.")));
        generationDestinationPath = new TextBlock
        {
            FontSize = 11, Foreground = assistantMutedBrush, TextTrimming = TextTrimming.CharacterEllipsis,
            VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(8, 0, 0, 0)
        };
        // Single compact row: button keeps its width, the long path is ellipsized.
        var generationDestination = new Grid
        {
            ColumnDefinitions = new ColumnDefinitions("Auto,*"),
            Children = { chooseGenerationDestination, generationDestinationPath }
        };
        Grid.SetColumn(generationDestinationPath, 1);

        conversationScroll.Content = conversation;
        conversationScroll.ScrollChanged += OnConversationScrollChanged;
        conversationScroll.PropertyChanged += OnConversationScrollPropertyChanged;
        AutomationProperties.SetName(conversationScroll, Local("对话历史", "Conversation history"));
        var emptyPanel = new StackPanel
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
                },
                AssistantSetupPrompt(),
                AssistantExampleButton(Labels.AiExample1),
                AssistantExampleButton(Labels.AiExample2),
                AssistantExampleButton(Labels.AiExample3)
            }
        };
        assistantEmpty = emptyPanel;
        // Scroll the empty state so a short window keeps it out of the controls below.
        var emptyViewport = new Grid { Children = { emptyPanel } };
        assistantEmptyScroll = new ScrollViewer
        {
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = emptyViewport,
            ClipToBounds = true
        };
        assistantEmptyScroll.SizeChanged += (_, _) => emptyViewport.MinHeight = assistantEmptyScroll.Bounds.Height;
        var history = new Grid { Margin = new Thickness(12, 0), ClipToBounds = true };
        history.Children.Add(conversationScroll);
        history.Children.Add(assistantEmptyScroll);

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
            Children = { shareFrame, shareAnyFrame, shareShots, shareProject, shareMedia, shareNodes, shareSpeech, allowEdit,
                new TextBlock { Text = Local("按服务地址记住选项。发送画面需要支持图片的模型。",
                    "Selections are saved per endpoint. Frames require a vision model."), TextWrapping = TextWrapping.Wrap,
                    Foreground = assistantMutedBrush, FontSize = 11 } }
        };
        contextToggle = new ToggleButton
        {
            IsChecked = false, FontSize = 11, Foreground = assistantMutedBrush,
            Background = Brushes.Transparent, BorderThickness = new Thickness(0),
            Padding = new Thickness(0, 3), HorizontalContentAlignment = HorizontalAlignment.Left,
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        contextToggle.IsCheckedChanged += (_, _) =>
        {
            bool open = contextToggle.IsChecked == true;
            contextOptions.IsVisible = open;
            UpdateAssistantContextSummary();
        };
        shareProject.IsCheckedChanged += (_, _) =>
        {
            allowEdit.IsEnabled = shareProject.IsChecked == true && autoEdit.IsChecked != true && assistantCancel == null;
            SaveGrants();
        };
        shareFrame.IsCheckedChanged += (_, _) => SaveGrants();
        shareAnyFrame.IsCheckedChanged += (_, _) => SaveGrants();
        shareShots.IsCheckedChanged += (_, _) => SaveGrants();
        shareMedia.IsCheckedChanged += (_, _) => SaveGrants();
        shareNodes.IsCheckedChanged += (_, _) => SaveGrants();
        autoEdit.IsCheckedChanged += (_, _) =>
        {
            bool direct = autoEdit.IsChecked == true;
            shareAnyFrame.IsVisible = !direct;
            shareProject.IsVisible = shareMedia.IsVisible = shareNodes.IsVisible = allowEdit.IsVisible = !direct;

            allowEdit.IsEnabled = assistantCancel == null && shareProject.IsChecked == true && !direct;
            SaveGrants();
        };
        shareSpeech.IsCheckedChanged += (_, _) => SaveGrants();
        ToolTip.SetTip(autoEdit, Local("自动访问当前工程、素材、任意帧和效果。修改可撤销。", "Access this project, media, frames and effects. Edits are undoable."));
        allowEdit.IsCheckedChanged += (_, _) => SaveGrants();
        UpdateAssistantContextSummary();
        ConfigureAssistantYolo();
        RefreshGenerationDestination();
        assistantYolo.Margin = new Thickness(14, 0, 0, 0);
        assistantYolo.VerticalAlignment = VerticalAlignment.Center;
        // Wrap on narrow panels so both modes share one compact row when width allows.
        var modeToggles = new WrapPanel { Children = { autoEdit, assistantYolo } };
        var contextBody = new StackPanel
        {
            Spacing = 5, Margin = new Thickness(12, 7, 12, 0),
            Children = { modeToggles, generationDestination, contextToggle, contextOptions }
        };

        // Bound the entire settings area, including wrapping labels on narrow docks.
        var context = new ScrollViewer
        {
            Content = contextBody, MaxHeight = 180,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto
        };
        contextToggle.IsCheckedChanged += (_, _) =>
        {
            if (contextToggle.IsChecked != true) context.Offset = default;
            else Dispatcher.UIThread.Post(() => shareFrame.BringIntoView(), DispatcherPriority.Loaded);
        };

        question.AddHandler(InputElement.KeyDownEvent, OnAssistantQuestionKeyDown, RoutingStrategies.Tunnel);
        AutomationProperties.SetName(question, Labels.AiPrompt);
        sendQuestion = ActionButton(Labels.Ask, () =>
        {
            if (assistantCancel != null && string.IsNullOrWhiteSpace(question.Text)) StopAssistant();
            else _ = AskAssistant();
        });
        sendQuestion.MinWidth = 68;
        sendQuestion.MinHeight = 36;
        sendQuestion.Margin = new Thickness(8, 0, 0, 0);
        sendQuestion.Padding = new Thickness(12, 6);
        sendQuestion.VerticalAlignment = VerticalAlignment.Bottom;
        sendQuestion.Background = assistantSendBrush;
        sendQuestion.BorderBrush = userBorderBrush;
        sendQuestion.Foreground = assistantTextBrush;
        question.TextChanging += (_, _) => UpdateAssistantSendButton(assistantCancel != null);

        var composerBox = new Border
        {
            Child = question, Background = assistantComposerBrush,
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
            RowDefinitions = new RowDefinitions("Auto,Auto,Auto,*,Auto,Auto,Auto")
        };
        layout.SizeChanged += (_, e) =>
            context.MaxHeight = Math.Clamp(e.NewSize.Height * 0.30, 50, 260);
        layout.Children.Add(header);
        Grid.SetRow(assistantStrip, 1);
        layout.Children.Add(assistantStrip);
        Grid.SetRow(modelBar, 2);
        layout.Children.Add(modelBar);
        Grid.SetRow(history, 3);
        layout.Children.Add(history);
        Grid.SetRow(suggestionCard, 4);
        layout.Children.Add(suggestionCard);
        Grid.SetRow(context, 5);
        layout.Children.Add(context);
        Grid.SetRow(composer, 6);
        layout.Children.Add(composer);
        assistantPanel = layout;
        void ApplyTheme() => ApplyAssistantTheme(layout.ActualThemeVariant == ThemeVariant.Light);
        layout.ActualThemeVariantChanged += (_, _) => ApplyTheme();
        ApplyTheme();
        RefreshAssistantConfiguration();
        UpdateAssistantEmptyState();
        UpdateAssistantSendButton(false);
        UpdateAssistantStatus();
        UpdateAssistantActions();
        return layout;
    }

    private Button AssistantExampleButton(string text)
    {
        var button = new Button
        {
            Content = new TextBlock
            {
                Text = text, FontSize = 11, Foreground = assistantMutedBrush,
                TextWrapping = TextWrapping.Wrap, TextAlignment = TextAlignment.Center, MaxWidth = 280
            },
            Background = suggestionBrush,
            BorderBrush = suggestionBorderBrush,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(6),
            Padding = new Thickness(10, 5),
            HorizontalAlignment = HorizontalAlignment.Center
        };
        AutomationProperties.SetName(button, text);
        ToolTip.SetTip(button, text);
        button.Click += (_, _) => UseAssistantExample(text);
        return button;
    }

    private void RefreshAssistantConfiguration()
    {
        try
        {
            var settings = ReadAssistantSettings();
            if (assistantDisplayedEndpoint != settings.Endpoint.AbsoluteUri)
            {
                assistantScannedModels.Clear();
                assistantDisplayedEndpoint = settings.Endpoint.AbsoluteUri;
                LoadGrants(assistantDisplayedEndpoint);
            }
            assistantTarget.Text = $"{Local("服务", "Service")} · {AssistantServiceIdentity(settings.Endpoint)}";
            UpdateAssistantModelChoices(settings.EffectiveModel);
            ResumeLastChat();
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException)
        {
            assistantDisplayedEndpoint = null;
            LoadGrants(null);
            assistantScannedModels.Clear();
            assistantTarget.Text = Labels.AiConfig;
            UpdateAssistantModelChoices(Assistant.DefaultModel);
        }
        UpdateAssistantActions();
    }

    private void UpdateAssistantModelChoices(string? selected = null)
    {
        if (assistantModelChoices == null) return;
        selected ??= assistantSessionModel;
        if (string.IsNullOrWhiteSpace(selected))
        {
            try { selected = ReadAssistantSettings().EffectiveModel; }
            catch (Exception ex) when (ex is ArgumentException or InvalidOperationException) { selected = Assistant.DefaultModel; }
        }
        var models = assistantScannedModels.Concat([selected]).Distinct(StringComparer.Ordinal).ToArray();
        assistantModelsRefreshing = true;
        assistantModelChoices.ItemsSource = models;
        assistantModelChoices.SelectedItem = selected;
        assistantSessionModel = assistantModelChoices.SelectedItem as string ?? selected;
        assistantModelsRefreshing = false;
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

    private void UpdateAssistantEmptyState()
    {
        if (assistantEmpty is null || assistantEmptyScroll is null || clearChat is null || conversationScroll is null) return;
        bool empty = conversation.Children.Count == 0;
        assistantEmpty.IsVisible = empty;
        assistantEmptyScroll.IsVisible = empty;
        conversationScroll.IsVisible = !empty;
        clearChat.IsEnabled = !empty && assistantCancel == null;
    }

    private double AssistantScrollGap() =>
        Math.Max(0, conversationScroll.Extent.Height - conversationScroll.Viewport.Height - conversationScroll.Offset.Y);

    private void OnConversationScrollPropertyChanged(object? sender, AvaloniaPropertyChangedEventArgs e)
    {
        // Offset changes are synchronous and atomic with user gestures, unlike ScrollChanged
        // batching, so a scroll away cancels follow even when extent grows in the same frame.
        // Content growth leaves Offset untouched and therefore keeps follow armed.
        if (!ReferenceEquals(sender, conversationScroll) || e.Property != ScrollViewer.OffsetProperty) return;
        if (e.OldValue is Vector oldOffset && e.NewValue is Vector newOffset && oldOffset.Y == newOffset.Y) return;
        assistantFollow = AssistantScrollGap() <= 1;
    }

    private void OnConversationScrollChanged(object? sender, ScrollChangedEventArgs e)
    {
        if (!ReferenceEquals(sender, conversationScroll) ||
            e.Source is ScrollViewer inner && !ReferenceEquals(inner, conversationScroll)) return;
        if (assistantFollow) ScrollAssistantToEnd();
    }

    private void ScrollAssistantToEnd()
    {
        if (!assistantFollow || assistantScrollPending) return;
        assistantScrollPending = true;
        Dispatcher.UIThread.Post(() =>
        {
            assistantScrollPending = false;
            if (!windowClosed && assistantFollow && conversation.Children.Count != 0 &&
                AssistantScrollGap() > 0.5) conversationScroll.ScrollToEnd();
        }, DispatcherPriority.Background);
    }

    private string AssistantContextSummary()
    {
        var selected = new List<string>();
        if (shareFrame.IsChecked == true) selected.Add(Local("当前帧", "Frame"));
        if (shareAnyFrame.IsVisible && shareAnyFrame.IsChecked == true) selected.Add(Local("任意帧", "Any frame"));
        if (shareShots.IsChecked == true) selected.Add(Local("镜头采样", "Shots"));
        if (shareProject.IsVisible && shareProject.IsChecked == true) selected.Add(Local("工程", "Project"));
        if (shareMedia.IsVisible && shareMedia.IsChecked == true) selected.Add(Local("素材", "Media"));
        if (shareNodes.IsVisible && shareNodes.IsChecked == true) selected.Add(Local("节点", "Nodes"));
        if (autoEdit.IsChecked == true) selected.Add(Local("自主剪辑", "Autonomous edit"));
        else if (allowEdit.IsChecked == true) selected.Add(Local("剪辑建议", "Edit suggestion"));
        if (shareSpeech.IsChecked == true) selected.Add(Local("台词与静音", "Speech and silence"));
        return selected.Count == 0 ? Local("关闭", "Off") : string.Join(" · ", selected);
    }

    private void UpdateAssistantContextSummary()
    {
        if (contextToggle is null || contextOptions is null) return;
        string label = Local("上下文", "Context");
        string summary = AssistantContextSummary();
        contextToggle.Content = new TextBlock { Text = $"{(contextOptions.IsVisible ? "▾" : "▸")} {label} · {summary}",
            TextWrapping = TextWrapping.Wrap };
        AutomationProperties.SetName(contextToggle, $"{label}: {summary}");
        ToolTip.SetTip(contextToggle, $"{label} · {summary}");
    }

    private static string AssistantFailureText(AssistantFailureKind kind) => kind switch
    {
        AssistantFailureKind.Stopped => Labels.AiStopped,
        AssistantFailureKind.Config => Labels.AiConfig,
        AssistantFailureKind.Network => Labels.AiErrorHttp,
        AssistantFailureKind.Api => Labels.AiErrorApi,
        AssistantFailureKind.Timeout => Labels.AiErrorTimeout,
        AssistantFailureKind.BadResponse => Labels.AiErrorBadResponse,
        AssistantFailureKind.TooLarge => Labels.AiErrorTooLarge,
        AssistantFailureKind.ToolLimit => Labels.AiErrorToolLimit,
        _ => Labels.AiErrorUnknown
    };

    private static string AssistantFailureMessage(AssistantFailure failure) =>
        failure.Kind == AssistantFailureKind.Generation ? GenerationError(failure.Detail) :
        failure is { Kind: AssistantFailureKind.TooLarge, Detail: "Context too large" }
            ? Local("请求上下文过大，请减少共享内容或新建会话。", "Request context too large. Share less or start a new chat.")
            : AssistantChat.ComposeStatus(AssistantFailureText(failure.Kind), failure.Detail,
                null, false, null, null) ?? AssistantFailureText(failure.Kind);

    private void UpdateAssistantStatus()
    {
        if (assistantStrip is null) return;
        string? errorText = assistantFailure is { } failure ? AssistantFailureMessage(failure) : null;
        string? queuedText = assistantQueuedPrompt != null
            ? (assistantQueuedReplaced ? Labels.AiQueuedReplaced : Labels.AiQueued)
            : null;
        bool busy = assistantCancel is { IsCancellationRequested: false };
        string? body = AssistantChat.ComposeStatus(errorText, null,
            queuedText, busy, Labels.AiBusy, null);
        assistantStrip.Text = body ?? "";
        assistantStrip.IsVisible = body != null;
        assistantStrip.Foreground = errorText != null ? assistantErrorBrush
            : busy ? assistantTextBrush : assistantMutedBrush;
    }

    private void UpdateAssistantActions()
    {
        if (retryAssistant is null || clearChat is null) return;
        retryAssistant.IsVisible = assistantCancel == null && assistantFailure != null && assistantLastPrompt != null;
        chatHistory.IsEnabled = assistantCancel == null && assistantDisplayedEndpoint != null;
        clearChat.IsEnabled = conversation.Children.Count != 0 && assistantCancel == null;
    }

    private void UpdateAssistantSendButton(bool busy)
    {
        if (sendQuestion is null) return;
        busy = busy && assistantCancel is { IsCancellationRequested: false };
        bool stopping = busy && string.IsNullOrWhiteSpace(question.Text);
        string label = stopping ? Labels.AiStop : Labels.Ask;
        sendQuestion.Content = label;
        AutomationProperties.SetName(sendQuestion, label);
        ToolTip.SetTip(sendQuestion, stopping
            ? Local("停止当前请求", "Stop the current run")
            : busy
                ? Local("发送并排队（Enter）", "Send to queue (Enter)")
                : Local("发送（Enter）", "Send (Enter)"));
        UpdateAssistantStatus();
        UpdateAssistantActions();
    }

    private void OnAssistantQuestionKeyDown(object? sender, KeyEventArgs e)
    {
        if (e.Key == Key.ImeProcessed || e.Handled) return;
        bool shift = e.KeyModifiers.HasFlag(KeyModifiers.Shift);
        bool noOtherModifiers = (e.KeyModifiers & ~KeyModifiers.Shift) == KeyModifiers.None;
        if (!noOtherModifiers || !AssistantChat.EnterSends(e.Key == Key.Enter ? "enter" : "", shift, false)) return;
        e.Handled = true;
        _ = AskAssistant();
    }

    private void ClearAssistantChat()
    {
        if (assistantCancel != null) return;
        activeChat = null;
        newChatScope = null;
        conversation.Children.Clear();
        assistantFollow = true;
        suggestion.Children.Clear();
        assistantQueuedPrompt = null;
        assistantQueuedReplaced = false;
        assistantLastPrompt = null;
        assistantFailure = null;
        assistantRunGeneration++;
        answer = AssistantMessageText();
        UpdateAssistantEmptyState();
        UpdateAssistantStatus();
        UpdateAssistantActions();
        question.Focus();
    }

    private void UseAssistantExample(string text)
    {
        question.Text = text;
        question.Focus();
    }

    private void StopAssistant()
    {
        if (assistantCancel is not { } stop || stop.IsCancellationRequested) return;
        stop.Cancel();
        // Clear the waiting text at once; the cancelled run still finishes saving in the background.
        if (answer.Text == Labels.AiBusy)
        {
            answer.Text = Labels.AiStopped;
            answer.Foreground = assistantMutedBrush;
        }
        UpdateAssistantSendButton(busy: true);
    }

    private void RetryAssistantLast()
    {
        if (assistantLastPrompt is string prompt) StartAssistantLine(prompt, false);
    }

    // External resets (project switch, history replay, window shutdown) must not
    // wake up a queued line against a document that is being replaced.
    private void CancelAssistantForReset()
    {
        assistantQueuedPrompt = null;
        assistantQueuedReplaced = false;
        assistantCancel?.Cancel();
    }

    private void ShowSuggestion(EditProposal plan, long revision, long selectionAtSend)
    {
        bool Current() => selectionAtSend == selectionRevision && selected?.Id == plan.Sequence.Id && document.Revision == revision;
        if (!Current()) { status.Text = Labels.AiStale; return; }
        if (YoloEnabled)
        {
            Change(() => document.ApplyProposal(plan, revision));
            return;
        }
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
            try
            {
                if (!Current()) { status.Text = Labels.AiStale; return; }
                Change(() => document.ApplyProposal(plan, revision));
            }
            finally { ResumeAssistantQueue(); }
        });
        apply.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(apply);
        var reject = ActionButton(Labels.AiReject, () =>
        {
            suggestion.Children.Clear();
            ResumeAssistantQueue();
        });
        reject.HorizontalAlignment = HorizontalAlignment.Left;
        suggestion.Children.Add(reject);
    }

    private Task AskAssistant()
    {
        StartAssistantLine(question.Text?.Trim() ?? string.Empty, false);
        return Task.CompletedTask;
    }

    private void StartAssistantLine(string text, bool alreadyShown)
    {
        if (assistantCancel != null || suggestion.Children.Count != 0)
        {
            if (string.IsNullOrEmpty(text)) return;
            // Busy ⇒ queue (at most one line). The queued bubble is shown now
            // and the composer is cleared; the flush reuses it without a
            // second bubble. Replacing an earlier queued line keeps both
            // visible and states that the earlier one will not be sent.
            if (!alreadyShown)
            {
                conversation.Children.Add(AssistantBubble(true, AssistantMessageText(text)));
                question.Text = string.Empty;
                UpdateAssistantEmptyState();
                ScrollAssistantToEnd();
            }
            assistantQueuedReplaced = assistantQueuedPrompt != null;
            assistantQueuedPrompt = text;
            // A later toggle can revoke a queued grant, never add one.
            queuedContext = (Grants, assistantDisplayedEndpoint, sequenceViewer.Position, selectionRevision);
            UpdateAssistantStatus();
            UpdateAssistantActions();
            return;
        }
        if (string.IsNullOrWhiteSpace(text)) { question.Focus(); return; }
        _ = RunAssistantQueueAsync(text, alreadyShown);
    }

    private void ResumeAssistantQueue()
    {
        if (windowClosed || assistantCancel != null || suggestion.Children.Count != 0 ||
            assistantQueuedPrompt is not { Length: > 0 } prompt) return;
        assistantQueuedPrompt = null;
        assistantQueuedReplaced = false;
        _ = RunAssistantQueueAsync(prompt, true);
    }

    private async Task RunAssistantQueueAsync(string prompt, bool alreadyShown)
    {
        if (windowClosed) return;
        var scope = ChatScope();
        long generation = assistantRunGeneration;
        await restoringChat;
        if (windowClosed || scope != ChatScope() || assistantCancel != null ||
            generation != assistantRunGeneration && activeChat == null) return;
        await RunAssistantOnceAsync(prompt, alreadyShown);
        ResumeAssistantQueue();
    }

    private static string EditLabel(string name) => name switch
    {
        "track_add" => Local("添加轨道", "Add track"),
        "track_set" => Local("切换静音", "Set mute"),
        "title_add" => Local("插入文字", "Insert title"),
        "marker_add" => Local("添加标记", "Add marker"),
        "clip_place" or "clip_place_linked" => Local("放置素材", "Place media"),
        "clip_move" => Local("移动片段", "Move clip"),
        "clip_trim" => Local("修剪片段", "Trim clip"),
        "clip_split" => Local("切割片段", "Split clip"),
        "clip_delete" => Local("移除片段", "Remove clip"),
        "clip_slide" => Local("滑动", "Slide"),
        "clip_slip" => Local("滑移", "Slip"),
        "clip_speed" => Local("变速", "Change speed"),
        "clip_set" => Local("切换片段启用状态", "Set clip state"),
        "transition_remove" => Local("移除转场", "Remove transition"),
        "adjustment_add" => Local("添加调整图层", "Add adjustment layer"),
        "transition_add" => Local("添加转场", "Add transition"),
        "caption_track_add" => Local("添加字幕轨", "Add caption track"),
        "caption_add" => Local("插入字幕", "Insert caption"),
        "caption_update" => Local("更新字幕", "Update caption"),
        "caption_delete" => Local("删除字幕", "Remove caption"),
        "audio_gain" => Local("调整增益", "Adjust gain"),
        "audio_pan" => Local("调整声像", "Adjust pan"),
        "audio_fades" => Local("调整淡入淡出", "Adjust fades"),
        "effect_add" => Local("添加效果", "Add effect"),
        "effect_remove" => Local("删除效果", "Remove effect"),
        "effect_enable" => Local("切换效果启用状态", "Set effect state"),
        "effect_set_param" => Local("调整效果参数", "Set parameter"),
        "effect_keyframe" => Local("设置关键帧", "Set keyframe"),
        "undo" => Local("撤销上一步", "Undo last edit"),
        _ => name
    };

    private async Task RunAssistantOnceAsync(string prompt, bool alreadyShown)
    {
        var scope = ChatScope();
        if (activeChat != null && chatScope != scope)
        {
            status.Text = Local("工程或服务已切换，请选择历史会话或新建会话。", "Project or service changed. Select a conversation or start a new one.");
            return;
        }
        var grants = Grants;
        if (alreadyShown)
        {
            if (queuedContext.Endpoint != assistantDisplayedEndpoint) { status.Text = Labels.AiConfig; return; }
            grants &= queuedContext.Grants;
            if (queuedContext.Selection != selectionRevision) grants &= ~(AssistantGrants.Frame | AssistantGrants.Shots | AssistantGrants.Autonomous | AssistantGrants.Speech | AssistantGrants.Suggest);
        }
        if (grants.HasFlag(AssistantGrants.Autonomous))
            grants |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
        autoEdit.IsEnabled = false;
        using var stop = new CancellationTokenSource();
        long generation = ++assistantRunGeneration;
        bool Current() => !windowClosed && assistantRunGeneration == generation;
        assistantCancel = stop;
        assistantFailure = null;
        assistantLastPrompt = grants.HasFlag(AssistantGrants.Autonomous) ? null : prompt;
        if (!alreadyShown)
        {
            conversation.Children.Add(AssistantBubble(true, AssistantMessageText(prompt)));
            question.Text = string.Empty;
        }
        var answerBlock = AssistantMessageText(Labels.AiBusy);
        answer = answerBlock;
        var calls = new List<string>();
        var log = ToolLog(calls);
        var reasoning = new System.Text.StringBuilder();
        var reasoningLog = ReasoningLog(null);
        var reasoningBlock = (SelectableTextBlock)reasoningLog.Content!;
        string? ReasoningText()
        {
            lock (reasoning) return reasoning.Length == 0 ? null : reasoning.ToString();
        }
        int access = (int)grants;
        var prior = activeChat?.Turns ?? [];
        string pending = Guid.NewGuid().ToString("N");
        string? id = activeChat?.Id;
        bool completed = false;
        bool ended = false;
        Task<AssistantThread>? saving = null;
        long nextSave = Environment.TickCount64 + 1500;
        void Checkpoint()
        {
            if (saving is not { IsCompletedSuccessfully: true } || Environment.TickCount64 < nextSave) return;
            nextSave = Environment.TickCount64 + 1500;
            string savedId = saving.Result.Id;
            var update = new AssistantTurn(prompt, answerBlock.Text == Labels.AiBusy ? "" : answerBlock.Text ?? "",
                calls.ToArray(), access, pending, ReasoningText());
            saving = Task.Run(() => ChatStore(scope).Checkpoint(savedId, pending, update));
        }
        string WithPartial(string notice) => answerBlock.Text is { Length: > 0 } partial &&
            partial != Labels.AiBusy && partial != Labels.AiStopped
            ? partial + "\n\n" + notice : notice;
        void ReportTool(string name, bool? ok)
        {
            if (!Current()) return;
            if (ok == null) calls.Add("?" + name);
            else if (calls.Count > 0) calls[^1] = (ok.Value ? "" : "!") + name;
            log.IsVisible = true;
            log.Header = Local($"工具 · {calls.Count}  ", $"Tools · {calls.Count}  ") + CallLine(calls[^1]);
            ((TextBlock)log.Content!).Text = string.Join("\n", calls.Select(CallLine));
            Checkpoint();
            ScrollAssistantToEnd();
        }
        conversation.Children.Add(AssistantBubble(false, new StackPanel
            { Spacing = 5, Children = { reasoningLog, log, answerBlock } }));
        UpdateAssistantEmptyState();
        UpdateAssistantSendButton(true);
        UpdateAssistantStatus();
        UpdateAssistantActions();
        ScrollAssistantToEnd();
        question.Focus();
        shareSpeech.IsEnabled = shareFrame.IsEnabled = shareAnyFrame.IsEnabled = shareShots.IsEnabled = allowEdit.IsEnabled =
            shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = false;
        try
        {
            var settings = ReadAssistantSettings();
            // A config change outside Oak must not redirect a prompt already composed.
            if (settings.Endpoint.AbsoluteUri != assistantDisplayedEndpoint)
            {
                RefreshAssistantConfiguration();
                answerBlock.Text = Labels.AiConfig;
                return;
            }
            if (!string.IsNullOrWhiteSpace(assistantSessionModel)) settings = settings with { Model = assistantSessionModel };
            using var service = new Assistant(settings, assistantTransport());
            reasoningLog.Expanded += (_, _) => reasoningBlock.Text = ReasoningText();
            bool reasoningUpdatePending = false;
            service.ReasoningReceived += part =>
            {
                if (string.IsNullOrEmpty(part)) return;
                lock (reasoning)
                {
                    reasoning.Append(part);
                    if (reasoningUpdatePending) return;
                    reasoningUpdatePending = true;
                }
                Dispatcher.UIThread.Post(() =>
                {
                    if (!Current()) return;
                    lock (reasoning) reasoningUpdatePending = false;
                    reasoningLog.IsVisible = true;
                    if (reasoningLog.IsExpanded) reasoningBlock.Text = ReasoningText();
                    if (!ended && assistantCancel == stop) Checkpoint();
                    ScrollAssistantToEnd();
                });
            };
            saving = Task.Run(() => ChatStore(scope).Append(id, new AssistantTurn(prompt, "", [], access, pending)));
            long revision = document.Revision, selectionAtSend = selectionRevision;
            var project = document;
            var active = selected;
            var generationProfiles = App.Smoke ? new GenerationSettings(null, null) : GenerationStore.Load(OakPaths.Current);
            bool canGenerate = generationProfiles.Image != null || generationProfiles.Video != null;
            AutonomousTools? host = null;
            bool auditing = false;
            EditProposal? plan = null;
            var steps = new List<string>();
            bool renewed = false;
            while (true)
            {
                bool direct = grants.HasFlag(AssistantGrants.Autonomous);
                if (direct) grants |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
                bool overview = grants.HasFlag(AssistantGrants.Project);
                bool media = grants.HasFlag(AssistantGrants.Media);
                bool nodes = grants.HasFlag(AssistantGrants.Nodes);
                bool speech = grants.HasFlag(AssistantGrants.Speech);
                bool propose = !direct && overview && grants.HasFlag(AssistantGrants.Suggest);
                assistantLastPrompt = direct ? null : prompt;
                access = (int)grants;
                if (direct || propose) EnsureApplied();
                if (direct && active == null) { answerBlock.Text = Labels.Select; return; }
                if (host == null && active is Sequence sequence &&
                    (direct || canGenerate || grants.HasFlag(AssistantGrants.AnyFrame) || speech))
                {
                    host = new AutonomousTools(project, sequence, true, true,
                        () => Current() && !stop.IsCancellationRequested && document == project &&
                            selectionRevision == selectionAtSend && selected?.Id == sequence.Id &&
                            assistantDisplayedEndpoint == settings.Endpoint.AbsoluteUri,
                        edit => Change(edit)) { SpeechEnabled = speech };
                    var generationDestination = CurrentGenerationDestination();
                    host.EnableGeneration(generationProfiles,
                        Path.Combine(OakPaths.Current.Data, "generated"), async (profile, request, token) =>
                        {
                            byte[]? result = await ConfirmGeneration(profile, request, token);
                            if (result == null) stop.Cancel();
                            return result;
                        }, (target, token) => CaptureAssistantFrame(target, token, 1536), destination: async token =>
                        {
                            string? selected = await generationDestination.ResolveAsync(
                                !YoloEnabled, PickGenerationDestination, token);
                            if (selected == null) stop.Cancel();
                            if (Current()) RefreshGenerationDestination();
                            return selected;
                        }, saved: path =>
                        {
                            if (Current()) ShowGeneratedDestination(path);
                        });
                    host.ShowGenerated = async (target, token) =>
                    {
                        var frame = await CaptureAssistantFrame(target, token, 512);
                        if (!Current() || token.IsCancellationRequested) return;
                        var thumbnail = new Avalonia.Media.Imaging.Bitmap(new MemoryStream(frame.Png));
                        var picture = new Image { Source = thumbnail, MaxHeight = 220, Stretch = Stretch.Uniform };
                        picture.DetachedFromVisualTree += (_, _) => { picture.Source = null; thumbnail.Dispose(); };
                        conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, picture));
                        ScrollAssistantToEnd();
                    };
                }
                if (host != null) host.SpeechEnabled = speech;
                if (direct && host != null && !auditing)
                {
                    auditing = true;
                    var audit = AssistantMessageText(Local("自主剪辑 · 尚未执行修改", "Autonomous edit · no changes yet"));
                    conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, audit));
                    host.Edited += name =>
                    {
                        steps.Add(CallLabel(name));
                        audit.Text = Local($"已执行 {steps.Count} 步 · 可逐步撤销", $"{steps.Count} edits · undo one step at a time") +
                            "\n" + string.Join(" → ", steps);
                        ScrollAssistantToEnd();
                    };
                }
                Action<string, System.Text.Json.Nodes.JsonObject>? resolve = null;
                if (propose)
                {
                    if (active == null) { answerBlock.Text = Labels.Select; return; }
                    var tracks = project.Tracks(active.Value.Id);
                    resolve = (name, args) => plan = EditProposal.Resolve(active.Value, tracks, name, args);
                }
                bool accessGranted = false;
                async Task<bool> RequestAccess(AssistantGrants requested, CancellationToken token)
                {
                    requested = AssistantAccessScope(requested);
                    if (requested == AssistantGrants.None || !Current() || token.IsCancellationRequested) return false;
                    var choice = await ConfirmAssistantAccess(requested, token);
                    if (choice == AssistantAccessChoice.Denied || !Current() || token.IsCancellationRequested) return false;
                    if (choice == AssistantAccessChoice.Always) RememberAssistantAccess(requested);
                    grants |= requested;
                    access = (int)grants;
                    accessGranted = true;
                    Checkpoint();
                    return true;
                }
                var (frames, frameNotices) = await AssistantFrames(grants,
                    alreadyShown ? queuedContext.Position : sequenceViewer.Position, stop.Token, direct);
                if (!Current()) return;
                if (frameNotices.Count != 0)
                {
                    var notice = AssistantMessageText(string.Join("\n", frameNotices));
                    notice.Foreground = assistantMutedBrush;
                    conversation.Children.Insert(conversation.Children.Count - 1, AssistantBubble(false, notice));
                    ScrollAssistantToEnd();
                }
                if (assistantDisplayedEndpoint != settings.Endpoint.AbsoluteUri) { answerBlock.Text = Labels.AiConfig; return; }
                Task<AssistantFrame> Inspect(AssistantPreview target, CancellationToken token) => CaptureAssistantFrame(target, token);
                var permissions = new AssistantPermissions(grants, RequestAccess, direct ? null : host, YoloEnabled);
                var environment = AssistantEnvironment.Describe(project, active,
                    alreadyShown ? queuedContext.Position : sequenceViewer.Position, grants);
                string requestPrompt = renewed ? AssistantAccessPrompt(prompt, grants, steps) : prompt;
                var text = await TypeAnswer(delta => service.AskAsync(requestPrompt, overview, media, project.AssistantRead,
                    stop.Token, resolve, nodes, extended: true, delta: delta, frames: frames,
                    autonomous: direct ? host : null, preview: active != null ? Inspect : null,
                    history: prior, toolStatus: ReportTool, permissions: permissions, environment: environment), answerBlock, Current, stop.Token, Checkpoint);
                if (!Current()) return;
                if (accessGranted && !stop.IsCancellationRequested)
                {
                    if (text.Length != 0) answerBlock.Text = text;
                    renewed = true;
                    continue;
                }
                if (!stop.IsCancellationRequested)
                {
                    if (plan != null) ShowSuggestion(plan, revision, selectionAtSend);
                    answerBlock.Text = text;
                    completed = true;
                }
                else
                {
                    answerBlock.Text = WithPartial(Labels.AiStopped);
                    answerBlock.Foreground = assistantMutedBrush;
                }
                break;
            }
        }
        catch (Exception ex)
        {
            if (!Current()) return;
            var failure = AssistantChat.Classify(ex, stop.IsCancellationRequested);
            if (failure.Kind == AssistantFailureKind.Stopped)
            {
                answerBlock.Text = WithPartial(Labels.AiStopped);
                answerBlock.Foreground = assistantMutedBrush;
            }
            else
            {
                assistantFailure = failure;
                answerBlock.Text = WithPartial(AssistantFailureMessage(failure));
                if ((grants & (AssistantGrants.Frame | AssistantGrants.AnyFrame | AssistantGrants.Shots)) != 0 &&
                    failure.Kind == AssistantFailureKind.Api)
                    answerBlock.Text += Local(" 请检查模型是否支持图片输入。", " Check whether the model accepts images.");
                answerBlock.Foreground = assistantErrorBrush;
            }
        }
        finally
        {
            ended = true;
            if (assistantRunGeneration == generation)
            {
                if (calls.LastOrDefault() is { } last && last.StartsWith('?')) ReportTool(last[1..], false);
                if (saving != null)
                {
                    try
                    {
                        var draft = await saving;
                        var turn = new AssistantTurn(prompt, answerBlock.Text ?? "", calls.ToArray(), access,
                            completed ? null : pending, ReasoningText());
                        var saved = await Task.Run(() => ChatStore(scope).Checkpoint(draft.Id, pending, turn));
                        if (Current() && ChatScope() == scope)
                        {
                            activeChat = saved;
                            chatScope = scope;
                        }
                    }
                    catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or
                        InvalidDataException or KeyNotFoundException or System.Text.Json.JsonException)
                    {
                        status.Text = Local("会话保存失败。", "Chat could not be saved.");
                    }
                }
                assistantCancel = null;
                if (!windowClosed)
                {
                    autoEdit.IsEnabled = true;
                    allowEdit.IsEnabled = shareProject.IsChecked == true && autoEdit.IsChecked != true;
                    shareSpeech.IsEnabled = shareFrame.IsEnabled = shareAnyFrame.IsEnabled = shareShots.IsEnabled = shareProject.IsEnabled = shareMedia.IsEnabled = shareNodes.IsEnabled = question.IsEnabled = true;
                    UpdateAssistantEmptyState();
                    UpdateAssistantSendButton(false);
                    UpdateAssistantStatus();
                    UpdateAssistantActions();
                    UpdateAssistantContextSummary();
                    ScrollAssistantToEnd();
                }
            }
        }
    }
}
