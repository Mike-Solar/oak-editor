using System.Globalization;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform.Storage;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private sealed record SpeechSource(string Label, ulong Viewer, double Duration, ulong? Sequence)
    {
        public override string ToString() => Label;
    }

    private void SpeechDialog()
    {
        if (selected is not { } seq) return;
        EnsureApplied();
        transport.Stop();
        sequenceViewer.EndOverlay();
        var project = document;
        var speech = SpeechService.Default;
        long openedRevision = project.Revision;

        static double Seconds(Rational time) => time.Denominator > 0
            ? (double)time.Numerator / time.Denominator : 0;
        var sources = project.Sequences.Select(sequence => new SpeechSource(
                $"{Local("序列", "Sequence")} · {sequence.Name}", sequence.Id, Seconds(project.Length(sequence.Id)), sequence.Id))
            .Concat(project.Sources.Where(source => source.HasAudio).Select(source =>
            {
                string name = Path.GetFileName(source.Path);
                if (name.Length == 0) name = $"{Local("素材", "Media")} {source.Id}";
                string kind = source.Width > 0 ? Local("视频", "Video") : Local("音频", "Audio");
                return new SpeechSource($"{kind} · {name}", source.Id, Seconds(source.Length), null);
            })).ToArray();
        var source = new ComboBox
        {
            Tag = "speech-source", ItemsSource = sources,
            SelectedIndex = Math.Max(0, Array.FindIndex(sources, item => item.Sequence == seq.Id)),
            HorizontalAlignment = HorizontalAlignment.Stretch
        };
        var modelPath = new TextBox { Tag = "speech-model", Text = speech.ModelPath, IsReadOnly = true };
        string[] codes = ["auto", "zh", "en", "ja", "ko", "fr", "de", "es", "ru", "pt", "it"];
        string[] names = [Local("自动检测", "Automatic"), "中文", "English", "日本語", "한국어", "Français",
            "Deutsch", "Español", "Русский", "Português", "Italiano"];
        if (!codes.Contains(speech.Language)) { codes = [.. codes, speech.Language]; names = [.. names, speech.Language]; }
        var language = new ComboBox { ItemsSource = names, SelectedIndex = Array.IndexOf(codes, speech.Language),
            HorizontalAlignment = HorizontalAlignment.Stretch, Tag = "speech-language" };
        var modelState = new TextBlock { TextWrapping = TextWrapping.Wrap };
        var browse = new Button { Tag = "speech-browse", Content = Local("选择模型…", "Choose model…") };
        var download = new Button { Tag = "speech-download", Content = Local("下载多语言 base 模型", "Download multilingual base") };
        var transcribe = new Button { Tag = "speech-transcribe", Content = Local("转写", "Transcribe"), IsDefault = true };
        var generate = new Button { Tag = "speech-generate", Content = Local("生成新字幕轨", "Generate caption track") };
        var cancelWork = new Button { Tag = "speech-cancel", Content = Labels.Discard, IsEnabled = false };
        var close = new Button { Content = Local("关闭", "Close"), IsCancel = true };
        var bar = new ProgressBar { Tag = "speech-progress", Minimum = 0, Maximum = 1, Height = 6 };
        var note = new TextBlock { Tag = "speech-status", TextWrapping = TextWrapping.Wrap };
        var error = new TextBlock { Tag = "speech-error", Foreground = Brushes.Orange, TextWrapping = TextWrapping.Wrap };
        var search = new TextBox { Tag = "speech-search", PlaceholderText = Local("搜索转写文本或时间", "Search transcript text or time") };
        var rows = new ListBox { Tag = "speech-results", Height = 230 };
        var dialog = new Window
        {
            Tag = "speech-dialog", Title = Local("本地语音转写", "Local Speech Transcription"),
            Width = 720, SizeToContent = SizeToContent.Height, MaxHeight = Math.Max(420, Bounds.Height - 40),
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };

        bool busy = false, closed = false;
        int runVersion = 0;
        CancellationTokenSource? operation = null;
        SpeechSegment[] transcript = [];
        SpeechSource? transcriptSource = null;
        long transcriptRevision = project.Revision;
        string transcriptLanguage = "und";

        bool Current(long revision) => ReferenceEquals(document, project) && selected?.Id == seq.Id && project.Revision == revision;
        void Check(long revision)
        {
            if (!Current(revision)) throw new InvalidOperationException(Local(
                "工程或活动序列已更改，请重新打开语音转写。",
                "The project or active sequence changed; reopen Speech Transcription."));
        }
        bool ActiveTranscript() => transcriptSource is { } origin && origin.Sequence == seq.Id &&
            source.SelectedItem is SpeechSource choice && choice.Viewer == origin.Viewer && choice.Sequence == origin.Sequence;

        static string Stamp(double seconds)
        {
            var time = TimeSpan.FromSeconds(seconds);
            return string.Format(CultureInfo.InvariantCulture, "{0:00}:{1:00}:{2:00}.{3:000}",
                (int)time.TotalHours, time.Minutes, time.Seconds, time.Milliseconds);
        }
        static string Label(SpeechSegment segment) => $"{Stamp(segment.Start)} – {Stamp(segment.End)}  {segment.Text}";
        long Frame(double seconds)
        {
            if (!double.IsFinite(seconds) || seconds < 0) throw new InvalidDataException(Local(
                "转写包含无效时间。", "The transcript contains invalid timing."));
            return checked((long)Math.Round(seconds * seq.FrameRate.Numerator / seq.FrameRate.Denominator,
                MidpointRounding.AwayFromZero));
        }
        void Filter()
        {
            string query = search.Text?.Trim() ?? "";
            rows.ItemsSource = transcript.Where(segment => query.Length == 0 ||
                    Label(segment).Contains(query, StringComparison.OrdinalIgnoreCase))
                .Select(segment => new ListBoxItem
                {
                    Tag = segment, HorizontalContentAlignment = HorizontalAlignment.Stretch,
                    Content = new TextBlock { Text = Label(segment), TextWrapping = TextWrapping.Wrap }
                }).ToArray();
        }
        void Sync()
        {
            bool ready = speech.Ready;
            modelPath.Text = speech.ModelPath;
            modelState.Text = ready ? Local("模型已就绪。", "Model ready.") : Local(
                "请选择本地 GGML 模型或下载多语言 base 模型。",
                "Choose a local GGML model or download multilingual base.");
            language.IsEnabled = ready && !busy;
            browse.IsEnabled = download.IsEnabled = source.IsEnabled = !busy;
            transcribe.IsEnabled = !busy && ready && source.SelectedItem is SpeechSource choice &&
                double.IsFinite(choice.Duration) && choice.Duration > 0;
            cancelWork.IsEnabled = busy;
            generate.IsEnabled = !busy && transcript.Length > 0 && ActiveTranscript() && Current(transcriptRevision);
        }

        // Start transcription on the UI thread: ProjectDocument mixing belongs to it.
        async Task Run(string message, Func<CancellationToken, IProgress<double>, Task> work)
        {
            if (busy || closed) return;
            busy = true;
            int version = ++runVersion;
            using var request = new CancellationTokenSource();
            operation = request;
            note.Text = message;
            error.Text = "";
            bar.Value = 0;
            Sync();
            var progress = new Progress<double>(value =>
            {
                if (closed || !busy || version != runVersion || !double.IsFinite(value)) return;
                bar.Value = Math.Clamp(value, 0, 1);
                note.Text = $"{message} {bar.Value.ToString("P0", CultureInfo.CurrentCulture)}";
            });
            try
            {
                await work(request.Token, progress);
                request.Token.ThrowIfCancellationRequested();
                if (!closed) bar.Value = 1;
            }
            catch (OperationCanceledException) when (request.IsCancellationRequested)
            {
                if (!closed) note.Text = Labels.Cancelled;
            }
            catch (Exception ex)
            {
                if (!closed) error.Text = ex.Message;
            }
            finally
            {
                if (ReferenceEquals(operation, request)) operation = null;
                busy = false;
                if (!closed) Sync();
            }
        }

        language.SelectionChanged += (_, _) =>
        {
            if (language.SelectedIndex < 0 || busy || !speech.Ready) return;
            string code = codes[language.SelectedIndex];
            if (speech.Language == code) return;
            try { speech.Configure(speech.ModelPath, code); }
            catch (Exception ex) { error.Text = ex.Message; language.SelectedIndex = Array.IndexOf(codes, speech.Language); }
        };
        browse.Click += async (_, _) =>
        {
            try
            {
                using var file = (await dialog.StorageProvider.OpenFilePickerAsync(new()
                {
                    Title = Local("选择 Whisper GGML 模型", "Choose a Whisper GGML model"), AllowMultiple = false,
                    FileTypeFilter = [new FilePickerFileType("GGML") { Patterns = ["*.bin", "*.BIN"] }]
                })).FirstOrDefault();
                if (closed || file == null) return;
                string path = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
                speech.Configure(path, speech.Language);
                note.Text = Local("模型已配置。", "Model configured.");
                error.Text = "";
                Sync();
            }
            catch (Exception ex) { if (!closed) error.Text = ex.Message; }
        };
        download.Click += async (_, _) => await Run(Local("正在下载模型…", "Downloading model…"), async (cancel, progress) =>
        {
            await speech.DownloadAsync(progress, cancel);
            if (!closed) note.Text = Local("多语言 base 模型已就绪。", "Multilingual base model is ready.");
        });
        transcribe.Click += async (_, _) =>
        {
            if (source.SelectedItem is not SpeechSource choice) return;
            if (!double.IsFinite(choice.Duration) || choice.Duration <= 0)
            {
                error.Text = Local("所选来源没有有效时长。", "The selected source has no valid duration.");
                return;
            }
            long revision = openedRevision;
            await Run(Local("正在转写…", "Transcribing…"), async (cancel, progress) =>
            {
                Check(revision);
                var result = await speech.TranscribeAsync(project, choice.Viewer, 0, choice.Duration, progress, cancel);
                Check(revision);
                cancel.ThrowIfCancellationRequested();
                transcript = result;
                transcriptSource = choice;
                transcriptRevision = revision;
                transcriptLanguage = speech.Language == "auto" ? "und" : speech.Language;
                if (closed) return;
                Filter();
                note.Text = result.Length == 0 ? Local("没有检测到语音。", "No speech detected.") :
                    string.Format(CultureInfo.CurrentCulture, Local("转写完成：{0} 段。", "Transcribed {0} segments."), result.Length);
            });
        };
        search.TextChanged += (_, _) => Filter();
        source.SelectionChanged += (_, _) =>
        {
            transcript = [];
            transcriptSource = null;
            Filter();
            note.Text = "";
            Sync();
        };
        rows.SelectionChanged += (_, _) =>
        {
            if (rows.SelectedItem is not ListBoxItem { Tag: SpeechSegment segment } || !ActiveTranscript()) return;
            try
            {
                Check(transcriptRevision);
                sequenceViewer.Seek(Frame(segment.Start));
                error.Text = "";
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        generate.Click += (_, _) =>
        {
            try
            {
                Check(transcriptRevision);
                if (transcript.Length == 0 || !ActiveTranscript()) throw new InvalidOperationException(Local(
                    "请先转写活动序列。", "Transcribe the active sequence first."));
                var before = project.ReadCaptions(seq.Id);
                var after = before.AddTranscript($"{Local("语音转写", "Speech")} {before.Tracks.Count + 1}",
                    transcriptLanguage, transcript.Select(segment =>
                    {
                        long start = Frame(segment.Start);
                        return (start, Math.Max(start + 1, Frame(segment.End)), segment.Text);
                    }));
                Check(transcriptRevision);
                // One immutable replacement keeps the track and every cue in one undo step.
                Change(() => project.ReplaceCaptions(seq.Id, before, after));
                right.Select(2);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        cancelWork.Click += (_, _) =>
        {
            if (operation is not { IsCancellationRequested: false } request) return;
            note.Text = Local("正在取消…", "Cancelling…");
            cancelWork.IsEnabled = false;
            request.Cancel();
        };
        close.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => { closed = true; operation?.Cancel(); };
        dialog.Content = new ScrollViewer
        {
            Margin = new Thickness(16),
            Content = new StackPanel
            {
                Spacing = 10,
                Children =
                {
                    Field(Local("Whisper 模型", "Whisper model"), modelPath),
                    Row(browse, download), modelState,
                    Field(Local("语言", "Language"), language),
                    Field(Local("音频来源", "Audio source"), source),
                    Row(transcribe, generate, cancelWork, close), bar, note, error, search, rows
                }
            }
        };
        Sync();
        _ = dialog.ShowDialog(this);
    }
}
