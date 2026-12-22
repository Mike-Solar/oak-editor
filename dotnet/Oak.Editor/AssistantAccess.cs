using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Workspace
{
    private enum AssistantAccessChoice { Denied, Once, Always }

    private static AssistantGrants AssistantAccessScope(AssistantGrants requested)
    {
        if (requested.HasFlag(AssistantGrants.Suggest)) requested |= AssistantGrants.Project;
        if (requested.HasFlag(AssistantGrants.Autonomous))
            requested |= AssistantGrants.Project | AssistantGrants.Media | AssistantGrants.Nodes | AssistantGrants.AnyFrame;
        return requested;
    }

    private static string AssistantAccessLabel(AssistantGrants grant) => grant switch
    {
        AssistantGrants.Project => Local("读取工程、轨道、剪辑和标记", "Read project, tracks, clips and markers"),
        AssistantGrants.Media => Local("读取素材清单和完整路径", "Read the media list and full paths"),
        AssistantGrants.Nodes => Local("读取内置节点和 OpenFX 插件清单", "Read built-in node and OpenFX plugin lists"),
        AssistantGrants.Suggest => Local("创建需要你确认的剪辑建议", "Create edit proposals that require your confirmation"),
        AssistantGrants.Frame => Local("读取播放头处的当前帧", "Read the current frame at the playhead"),
        AssistantGrants.AnyFrame => Local("读取素材和序列的任意帧", "Read any media or sequence frame"),
        AssistantGrants.Shots => Local("读取序列镜头采样", "Read sequence shot samples"),
        AssistantGrants.Autonomous => Local("自主剪辑并直接修改当前序列（可撤销）", "Edit the current sequence autonomously (undoable)"),
        AssistantGrants.Speech => Local("检索素材和序列的台词及静音区间", "Search transcripts and silence across media and sequences"),
        _ => grant.ToString()
    };

    private static string AssistantAccessPromptName(AssistantGrants grant) => grant switch
    {
        AssistantGrants.Project => "project",
        AssistantGrants.Media => "media",
        AssistantGrants.Nodes => "nodes",
        AssistantGrants.Suggest => "edit suggestions",
        AssistantGrants.Frame => "current frame",
        AssistantGrants.AnyFrame => "arbitrary frames",
        AssistantGrants.Shots => "shot samples",
        AssistantGrants.Autonomous => "autonomous editing",
        AssistantGrants.Speech => "speech and silence",
        _ => grant.ToString()
    };

    private static AssistantGrants[] AssistantAccessFlags(AssistantGrants grants) =>
        new[] { AssistantGrants.Project, AssistantGrants.Media, AssistantGrants.Nodes, AssistantGrants.Suggest,
            AssistantGrants.Frame, AssistantGrants.AnyFrame, AssistantGrants.Shots,
            AssistantGrants.Autonomous, AssistantGrants.Speech }
        .Where(grant => grants.HasFlag(grant)).ToArray();

    private void RememberAssistantAccess(AssistantGrants requested)
    {
        // A cancelled run must not persist grants, especially after an endpoint change.
        if (assistantCancel is { IsCancellationRequested: true }) return;
        requested = AssistantAccessScope(requested);
        bool wasLoading = loadingGrants;
        loadingGrants = true;
        try
        {
            if (requested.HasFlag(AssistantGrants.Autonomous)) autoEdit.IsChecked = true;
            else
            {
                if (requested.HasFlag(AssistantGrants.Project)) shareProject.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Media)) shareMedia.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Nodes)) shareNodes.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Frame)) shareFrame.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.AnyFrame)) shareAnyFrame.IsChecked = true;
                if (requested.HasFlag(AssistantGrants.Shots)) shareShots.IsChecked = true;
            }
            if (requested.HasFlag(AssistantGrants.Suggest))
            {
                shareProject.IsChecked = true;
                allowEdit.IsChecked = true;
            }
            if (requested.HasFlag(AssistantGrants.Speech)) shareSpeech.IsChecked = true;
        }
        finally { loadingGrants = wasLoading; }
        SaveGrants();
    }

    private static string AssistantAccessPrompt(string prompt, AssistantGrants grants, IReadOnlyList<string> steps)
    {
        string granted = string.Join(", ", AssistantAccessFlags(grants).Select(AssistantAccessPromptName));
        string note = "\n\n[Oak UI permission update: The user granted these permissions for this turn: " + granted +
            ". Use the currently available tools and do not request these permissions again.";
        if (steps.Count != 0)
            note += " Already completed edit steps; do not repeat or undo them: " +
                string.Join(" -> ", steps.TakeLast(12)) + ". Read the current timeline before any further edit.";
        note += "]";
        const int limit = 8192;
        if (note.Length >= limit) note = note[..(limit - 1)] + "]";
        return prompt.Length + note.Length <= limit ? prompt + note : prompt[..(limit - note.Length)] + note;
    }

    private async Task<AssistantAccessChoice> ConfirmAssistantAccess(AssistantGrants requested, CancellationToken token)
    {
        if (windowClosed || token.IsCancellationRequested) return AssistantAccessChoice.Denied;
        if (YoloEnabled) return AssistantAccessChoice.Once;
        var once = new Button
        {
            Content = Local("本次允许", "Allow once"), Tag = "access-once", IsDefault = true
        };
        var always = new Button
        {
            Content = Local("始终允许", "Always allow"), Tag = "access-always"
        };
        var deny = new Button
        {
            Content = Local("拒绝", "Deny"), Tag = "access-deny", IsCancel = true
        };
        AutomationProperties.SetName(once, once.Content as string ?? "");
        AutomationProperties.SetName(always, always.Content as string ?? "");
        AutomationProperties.SetName(deny, deny.Content as string ?? "");
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        body.Children.Add(new TextBlock
        {
            Text = Local("Oak AI 请求以下权限：", "Oak AI requests the following access:"),
            TextWrapping = TextWrapping.Wrap
        });
        foreach (var grant in AssistantAccessFlags(requested))
            body.Children.Add(new TextBlock
            {
                Text = "• " + AssistantAccessLabel(grant), TextWrapping = TextWrapping.Wrap
            });
        if (requested.HasFlag(AssistantGrants.Suggest))
            body.Children.Add(new TextBlock
            {
                Text = Local("剪辑建议同时需要工程读取权限；建议修改仍需你确认。",
                    "Edit suggestions also require project read access; proposed changes still require your confirmation."),
                TextWrapping = TextWrapping.Wrap
            });
        body.Children.Add(new TextBlock
        {
            Text = Local("“本次允许”仅用于当前问题。“始终允许”按当前服务地址保存，可在 AI 上下文中取消。",
                "Allow once applies to this question. Always allow is saved for this endpoint and can be revoked in AI context options."),
            TextWrapping = TextWrapping.Wrap, Foreground = assistantMutedBrush
        });
        body.Children.Add(Row(once, always, deny));
        var dialog = new Window
        {
            Tag = "assistant-access", Title = Local("AI 请求访问权限", "AI access request"),
            Width = 500, MaxHeight = Math.Max(360, Bounds.Height - 40), SizeToContent = SizeToContent.Height,
            Background = Panels.Surface, Content = new ScrollViewer { Content = body },
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        once.Click += (_, _) => dialog.Close(AssistantAccessChoice.Once);
        always.Click += (_, _) => dialog.Close(AssistantAccessChoice.Always);
        deny.Click += (_, _) => dialog.Close(AssistantAccessChoice.Denied);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close(AssistantAccessChoice.Denied);
        }));
        return await dialog.ShowDialog<AssistantAccessChoice>(this);
    }

    /// <summary>
    /// Cancels active or queued runs, turns off YOLO and closes pending consent
    /// prompts when the AI endpoint changes, so stale work cannot persist grants
    /// for the new service.
    /// </summary>
    private void ResetAssistantEndpointState()
    {
        CancelAssistantForReset();
        yoloEnabled = false;
        SetAssistantYoloChecked(false);
        foreach (var dialog in OwnedWindows
            .Where(window => Equals(window.Tag, "assistant-yolo-warning") || Equals(window.Tag, "assistant-access"))
            .ToArray())
            dialog.Close();
    }
}
