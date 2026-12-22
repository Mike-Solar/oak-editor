using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    private AssistantThread? activeChat;
    private (string Project, string Endpoint) chatScope;
    private Button chatHistory = null!;

    private (string Project, string Endpoint) ChatScope() =>
        (HasWriterLease && targetLibrary != null ? $"library:{targetLibrary.Path}\n{liveRevision.Uuid}" :
            (document?.SavedPath ?? openedOve) is string path ? "file:" + Path.GetFullPath(path) : "session:" + document?.Id,
            assistantDisplayedEndpoint ?? "");

    private static AssistantHistory ChatStore((string Project, string Endpoint) scope) =>
        new(Path.Combine(WorkspaceState, "assistant-history"), scope.Project, scope.Endpoint);

    private static string CallLabel(string name) => name switch
    {
        "history" => Local("工程撤销记录", "Project undo history"),
        "generate_image" => Local("生成图片", "Generate image"),
        "generate_video" => Local("生成视频", "Generate video"),
        "timeline_get" => Local("查看时间线", "Read timeline"),
        "media_list" => Local("查看素材", "List media"),
        "transcribe_media" => Local("转录素材", "Transcribe media"),
        "transcribe_sequence" => Local("转录序列", "Transcribe sequence"),
        "get_transcript" => Local("读取台词", "Read transcript"),
        "search_transcripts" => Local("搜索台词", "Search transcripts"),
        "detect_silence" => Local("检测静音", "Detect silence"),
        "preview_frame" => Local("查看画面", "Preview frame"),
        "effect_types" => Local("查看效果库", "List effects"),
        "project_info" => Local("查看项目", "Read project"),
        _ => EditLabel(name)
    };

    private static string CallLine(string entry)
    {
        string name = entry.TrimStart('!', '?');
        string label = CallLabel(name);
        string state = entry.StartsWith('!') ? Local("未完成", "Incomplete") :
            entry.StartsWith('?') ? Local("调用中", "Running") : "✓";
        return $"{state}  {label}" + (label == name ? "" : $"   {name}");
    }

    private static Expander ToolLog(IReadOnlyList<string> calls) => new()
    {
        Tag = "assistant-tool-log", IsVisible = calls.Count > 0,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Header = Local($"工具调用 · {calls.Count}", $"Tools · {calls.Count}"),
        Content = new TextBlock { Text = string.Join("\n", calls.Select(CallLine)),
            TextWrapping = TextWrapping.Wrap, FontSize = 11, Foreground = assistantMutedBrush }
    };

    private static Expander ReasoningLog(string? reasoning) => new()
    {
        Tag = "assistant-reasoning", IsVisible = !string.IsNullOrEmpty(reasoning), IsExpanded = false,
        HorizontalAlignment = HorizontalAlignment.Stretch,
        Header = Local("思考内容", "Reasoning"),
        Content = new SelectableTextBlock { Text = reasoning, TextWrapping = TextWrapping.Wrap,
            FontSize = 11, LineHeight = 17, Foreground = assistantMutedBrush }
    };

    private Task restoringChat = Task.CompletedTask;
    private (string Project, string Endpoint)? newChatScope;

    private void ResumeLastChat()
    {
        RefreshGenerationDestination();
        restoringChat = RestoreLatestAsync();
    }

    private async Task RestoreLatestAsync()
    {
        if (assistantPanel == null || assistantDisplayedEndpoint == null || document == null ||
            assistantCancel != null || windowClosed) return;
        var scope = ChatScope();
        if (activeChat != null && chatScope != scope) ClearAssistantChat();
        if (activeChat != null || conversation.Children.Count != 0 || newChatScope == scope) return;
        long generation = assistantRunGeneration;
        var latest = await Task.Run(() => ChatStore(scope).List().FirstOrDefault());
        if (latest != null && !windowClosed && assistantRunGeneration == generation &&
            assistantCancel == null && scope == ChatScope() && conversation.Children.Count == 0)
            RestoreChat(latest);
    }

    private void RestoreChat(AssistantThread thread)
    {
        ClearAssistantChat();
        activeChat = thread;
        chatScope = ChatScope();
        foreach (var turn in thread.Turns)
        {
            conversation.Children.Add(AssistantBubble(true, AssistantMessageText(turn.Prompt)));
            answer = AssistantMessageText(turn.Pending == null ? turn.Answer :
                (turn.Answer + "\n" + Local("此轮未完成", "Incomplete turn")).Trim());
            conversation.Children.Add(AssistantBubble(false, new StackPanel
                { Spacing = 5, Children = { ReasoningLog(turn.Reasoning), ToolLog(turn.Tools), answer } }));
        }
        UpdateAssistantEmptyState();
        UpdateAssistantActions();
        ScrollAssistantToEnd();
    }

    private async void ShowChatHistory()
    {
        if (assistantCancel != null || assistantDisplayedEndpoint == null) return;
        var scope = ChatScope();
        var store = ChatStore(scope);
        var dialog = new Window { Title = Local("历史会话", "Chat history"), Width = 510, Height = 450,
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var list = new StackPanel { Spacing = 8 };
        var note = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 0, 0, 12),
            Text = Local("本机保存当前项目和服务的会话。打开后可继续聊天。", "Local chats for this project and service. Open a chat to continue.") };
        DockPanel.SetDock(note, Dock.Top);
        dialog.Content = new DockPanel { Margin = new Thickness(16),
            Children = { note, new ScrollViewer { Content = list } } };
        void Populate()
        {
            list.Children.Clear();
            foreach (var thread in store.List())
            {
                var open = ActionButton(thread.Title, () =>
                {
                    dialog.Close();
                    if (scope == ChatScope() && assistantCancel == null) RestoreChat(thread);
                });
                open.HorizontalAlignment = HorizontalAlignment.Stretch;
                open.HorizontalContentAlignment = HorizontalAlignment.Left;
                open.Content = new StackPanel { Children =
                {
                    new TextBlock { Text = thread.Title.Replace('\n',' '), MaxLines = 1, TextTrimming = TextTrimming.CharacterEllipsis },
                    new TextBlock { Text = $"{thread.Updated.LocalDateTime:g}  ·  {thread.Turns.Length} " + Local("轮", "turns"), FontSize = 11 }
                } };
                var rename = ActionButton(Local("重命名", "Rename"), () =>
                {
                    dialog.Close();
                    AskValue(Local("会话标题", "Chat title"), thread.Title, title =>
                    {
                        var renamed = store.Rename(thread.Id, title);
                        if (activeChat?.Id == thread.Id) activeChat = renamed;
                    });
                });
                DockPanel.SetDock(rename, Dock.Right);
                bool armed = false;
                var remove = new Button { Content = Local("删除", "Delete") };
                remove.Click += (_, _) =>
                {
                    if (!armed) { armed = true; remove.Content = Local("确认删除", "Confirm"); return; }
                    try
                    {
                        store.Delete(thread.Id);
                        if (activeChat?.Id == thread.Id) ClearAssistantChat();
                        Populate();
                    }
                    catch (IOException) { note.Text = Local("删除失败", "Delete failed"); }
                    catch (UnauthorizedAccessException) { note.Text = Local("无权删除", "Permission denied"); }
                };
                DockPanel.SetDock(remove, Dock.Right);
                list.Children.Add(new DockPanel { Children = { remove, rename, open } });
            }
            if (list.Children.Count == 0) list.Children.Add(new TextBlock { Text = Local("暂无会话", "No saved chats") });
        }
        Populate();
        await dialog.ShowDialog(this);
    }
}
