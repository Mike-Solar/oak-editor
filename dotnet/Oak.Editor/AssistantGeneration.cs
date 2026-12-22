using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Avalonia.Threading;
using Oak.Application;

internal sealed partial class Workspace
{
    private async Task<byte[]?> ConfirmGeneration(GenerationProfile profile, GenerationRequest request,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var submit = new Button { Content = Local("生成并导入", "Generate and import"), Tag = "generate-confirm" };
        var decline = new Button { Content = Labels.Discard, IsCancel = true };
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        void Line(string value) => body.Children.Add(new TextBlock { Text = value, TextWrapping = TextWrapping.Wrap });
        Line(new Uri(profile.BaseUrl).Authority + " · " + profile.Model);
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
        if (!await dialog.ShowDialog<bool>(this)) return null;
        token.ThrowIfCancellationRequested();
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false })
            { Timeout = TimeSpan.FromMinutes(5) };
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(30));
        return await new GenerationClient(http).GenerateAsync(profile, request, timeout.Token);
    }
}
