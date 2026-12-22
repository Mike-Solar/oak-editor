using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string GenerationError(string code) => code switch
    {
        "import" => Local("生成结果已返回，导入未完成。请先检查项目和存储空间，避免重复计费。",
            "Media returned but import did not finish. Check the project and disk space before paying for another request."),
        "timeout" => Local("生成等待超时，请先在服务商处查看任务状态。", "Generation timed out. Check the provider before retrying."),
        "network" => Local("无法连接生成服务，请检查网络和服务地址。", "Cannot reach the generation service. Check network and endpoint."),
        "response" => Local("无法读取生成结果，请检查接口协议和媒体格式。", "Cannot read generated media. Check the API protocol and format."),
        "parameters" => Local("生成参数无效，请检查模型、参考帧和尺寸。", "Check the generation model, reference frame and dimensions."),
        "HTTP 401" or "HTTP 403" => code + Local(" · 请检查生成服务的密钥、地域和模型权限。", " · Check generation API key, region and model access."),
        "HTTP 429" => Local("HTTP 429 · 生成服务限流，请检查额度。", "HTTP 429 · Generation rate limited. Check quota."),
        "HTTP 400" or "HTTP 422" => code + Local(" · 生成服务拒绝了参数，请检查模型、尺寸和参考图。", " · Check generation model, size and reference image."),
        "HTTP 404" => Local("HTTP 404 · 请检查生成接口地址和模型名称。", "HTTP 404 · Check generation endpoint and model name."),
        _ => Local("生成失败，请查看服务商任务记录。", "Generation failed. Check the provider’s job history.") +
            (code.StartsWith("HTTP ", StringComparison.Ordinal) ? " " + code : "")
    };

    private async Task<byte[]?> ConfirmGeneration(GenerationProfile profile, GenerationRequest request,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var adjusted = GenerationClient.OutputSize(profile, request);
        if (!await ApproveGeneration(profile, request, adjusted, token)) return null;
        token.ThrowIfCancellationRequested();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromMinutes(10) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        return await new GenerationClient(http).GenerateAsync(profile, adjusted, timeout.Token);
    }

    private async Task<bool> ApproveGeneration(GenerationProfile profile, GenerationRequest request,
        GenerationRequest adjusted, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (YoloEnabled) return true;
        var submit = new Button { Content = Local("生成并导入", "Generate and import"), Tag = "generate-confirm" };
        var decline = new Button { Content = Labels.Discard, IsCancel = true };
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        void Line(string value) => body.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Line(new Uri(profile.BaseUrl).Authority + " · " + profile.Model);
        if (adjusted != request)
            Line(Local($"请求的 {request.Width} × {request.Height} 超出模型范围，将按以下尺寸生成。",
                $"Requested {request.Width} × {request.Height} exceeds model limits. Output size follows."));
        request = adjusted;
        Line($"{request.Width} × {request.Height}" + (request.Video ? $" · {request.Seconds} s" : ""));
        Line(request.Prompt);
        using var preview = request.Reference == null ? null : new Bitmap(new MemoryStream(request.Reference));
        if (preview != null)
        {
            Line(Local("同时发送以下参考帧", "Also send this reference frame"));
            body.Children.Add(new Image { Source = preview, Height = 165, Stretch = Stretch.Uniform });
        }
        Line(Local("服务可能收费。停止等待不一定会取消服务端计费。", "Charges may apply. Stopping locally may not cancel provider billing."));
        body.Children.Add(Row(submit, decline));
        var dialog = new Window
        {
            Title = request.Video ? Local("生成视频", "Generate video") : Local("生成图片", "Generate image"),
            Width = 480, MaxHeight = Math.Max(360, Bounds.Height - 40), SizeToContent = SizeToContent.Height,
            Background = Panels.Surface, Content = new ScrollViewer { Content = body },
            WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        submit.Click += (_, _) => dialog.Close(true);
        decline.Click += (_, _) => dialog.Close(false);
        using var registration = token.Register(() => Dispatcher.UIThread.Post(() =>
        {
            if (dialog.IsVisible) dialog.Close(false);
        }));
        return await dialog.ShowDialog<bool>(this);
    }
}
