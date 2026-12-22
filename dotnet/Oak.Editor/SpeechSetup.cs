using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    // Shared by first run and the caption dialog. No model network access
    // until the user explicitly asks for a download.
    private Control SpeechSetup(Window owner, Action<bool> busyChanged, Action changed, SpeechDraft? draft = null)
    {
        var speech = SpeechService.Default;
        var paths = OakPaths.Current;
        string Current() => draft?.Selected ?? speech.ModelPath;
        void SelectModel(string path)
        {
            if (draft != null) draft.Selected = path;
            else speech.Configure(path, speech.Language);
        }
        var choice = new ComboBox
        {
            Tag = "speech-weights",
            ItemsSource = new[] { "Whisper Base · 148 MB", "Whisper Large v3 Turbo Q5 · 574 MB" },
            SelectedIndex = Current() == SpeechDownload.Turbo.Destination(paths) ? 1 : 0,
            HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Stretch
        };
        SpeechDownload Selected() => choice.SelectedIndex == 1 ? SpeechDownload.Turbo : SpeechDownload.Base;
        var browse = new Button { Tag = "speech-browse", Content = Local("选择本地模型…", "Choose local model…") };
        var download = new Button { Tag = "speech-download" };
        var cancel = new Button { Content = Labels.Discard, IsVisible = false };
        var progress = new ProgressBar { Maximum = 1, Height = 6, IsVisible = false };
        var status = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var url = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-url" };
        var destination = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-path" };
        var active = new TextBox { IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Tag = "speech-model" };
        var hint = SpeechAcceleration.Hint(Labels.Chinese);
        bool closed = false;
        CancellationTokenSource? running = null;

        void Refresh()
        {
            var model = Selected();
            url.Text = model.Url;
            destination.Text = model.Destination(paths);
            active.Text = File.Exists(Current()) ? Current() : Local("尚未配置", "Not configured");
            bool installed = File.Exists(destination.Text);
            bool current = installed && Current() == destination.Text;
            download.Content = current ? (draft == null ? Local("使用中", "In use") : Local("已选择", "Selected")) :
                installed ? Local("使用此模型", "Use model") :
                draft == null ? Local("下载并启用", "Download and use") : Local("下载并选择", "Download and select");
            download.IsEnabled = !current && running == null;
            choice.IsEnabled = browse.IsEnabled = running == null;
            cancel.IsVisible = progress.IsVisible = running != null;
        }
        choice.SelectionChanged += (_, _) => { status.Text = ""; Refresh(); };
        owner.Activated += (_, _) => { if (!closed && running == null) Refresh(); };
        owner.Closed += (_, _) => { closed = true; running?.Cancel(); };
        cancel.Click += (_, _) => running?.Cancel();
        browse.Click += async (_, _) =>
        {
            try
            {
                using var file = (await owner.StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = Local("选择可信的 Whisper GGML 模型", "Select a trusted Whisper GGML model"),
                    FileTypeFilter = [new FilePickerFileType("GGML") { Patterns = ["*.bin", "*.BIN"] }]
                })).FirstOrDefault();
                if (closed || file == null) return;
                SelectModel(file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly));
                status.Text = "";
                Refresh();
                changed();
            }
            catch (Exception ex) { if (!closed) status.Text = ex.Message; }
        };
        download.Click += async (_, _) =>
        {
            if (running != null || closed) return;
            var model = Selected();
            using var request = new CancellationTokenSource();
            running = request;
            busyChanged(true);
            progress.Value = 0;
            Refresh();
            try
            {
                string path = model.Destination(paths);
                if (File.Exists(path)) SelectModel(path);
                else
                {
                    status.Text = Local("正在下载并校验…", "Downloading and verifying…");
                    await speech.DownloadAsync(model, new Progress<double>(p =>
                    {
                        if (!closed && running == request) progress.Value = p;
                    }), request.Token, activate: draft == null);
                    if (!closed && draft != null) draft.Selected = path;
                }
                if (closed) return;
                status.Text = Local("模型已就绪", "Model ready");
                changed();
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested) { status.Text = Labels.Cancelled; }
            catch (Exception ex)
            {
                status.Text = Local("下载或校验失败，可展开下方手动下载。", "Download or verification failed. See manual download below.") + " " + ex.Message;
            }
            finally
            {
                running = null;
                if (!closed) { Refresh(); busyChanged(false); }
            }
        };
        Refresh();
        return new StackPanel
        {
            Spacing = 8,
            Children =
            {
                Field(draft == null ? Local("当前模型", "Current model") : Local("所选模型", "Selected model"), active), choice, Row(download, browse, cancel),
                progress, status,
                new Expander
                {
                    Tag = "speech-manual", Header = Local("手动下载与安装位置", "Manual download and location"),
                    Content = new StackPanel { Spacing = 6, Children =
                    {
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Local(
                            "复制链接到浏览器。将下载的文件按下方完整路径保存，再点“使用此模型”。也可以直接选择本地 .bin 文件。",
                            "Copy the link into your browser. Save the file at the exact path below and choose Use model, or select any trusted local .bin file.") },
                        url, destination
                    } }
                },
                new SelectableTextBlock { Text = hint, IsVisible = hint != null, TextWrapping = TextWrapping.Wrap }
            }
        };
    }
}
