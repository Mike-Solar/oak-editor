using Avalonia;
using Oak.Application;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Media;

internal sealed partial class Workspace
{
    private Control? setupPrompt;
    private static string SetupMarker => Path.Combine(OakPaths.Current.State, "assistant-setup-v1");

    private Control AssistantSetupPrompt()
    {
        var start = ActionButton(Local("设置 AI、生成模型和语音转写", "Set up AI, generation models and speech"), ShowAssistantSetup);
        var later = ActionButton(Local("跳过", "Skip"), DismissAssistantSetup);
        setupPrompt = Row(start, later);
        setupPrompt.HorizontalAlignment = Avalonia.Layout.HorizontalAlignment.Center;
        setupPrompt.IsVisible = !File.Exists(SetupMarker) && !File.Exists(AiSettingsFile);
        return setupPrompt;
    }

    private void DismissAssistantSetup()
    {
        if (setupPrompt != null) setupPrompt.IsVisible = false;
        if (App.Smoke) return;
        try
        {
            Directory.CreateDirectory(OakPaths.Current.State);
            File.WriteAllText(SetupMarker, "1");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { status.Text = ex.Message; }
    }

    /// <summary>Optional first-run setup: AI, image and video generation, then local speech.</summary>
    private void ShowAssistantSetup()
    {
        if (assistantCancel != null) return;
        var ai = AiPreferences();
        if (ai.Tab.Content is not Control aiContent)
        {
            ai.Cancel();
            return;
        }
        ai.Tab.Content = null;
        string title = Local("AI、生成模型与语音转写设置", "AI, generation model and speech setup");
        var dialog = new Window
        {
            Tag = "assistant-setup", Title = title, Width = 600,
            SizeToContent = SizeToContent.Height, MaxHeight = Math.Max(420, Bounds.Height - 40),
            Background = Panels.Surface, WindowStartupLocation = WindowStartupLocation.CenterOwner
        };
        AutomationProperties.SetName(dialog, title);

        var error = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var next = new Button { Tag = "setup-next", Content = Local("保存并继续", "Save and continue"), IsDefault = true };
        var skipAi = new Button { Tag = "setup-skip-ai", Content = Local("跳过 AI", "Skip AI") };
        var step1 = new StackPanel
        {
            Spacing = 10,
            Children =
            {
                new TextBlock
                {
                    Text = Local("步骤 1 / 3 · AI 助手（可选）", "Step 1 of 3 · AI assistant (optional)"),
                    FontSize = 16, FontWeight = FontWeight.SemiBold
                },
                new TextBlock
                {
                    TextWrapping = TextWrapping.Wrap,
                    Text = Local("可在此配置 AI 助手，也可稍后在偏好设置中更改。",
                        "Configure the AI assistant now or change it later in Preferences.")
                },
                aiContent, error, Row(next, skipAi)
            }
        };
        dialog.Content = new ScrollViewer { Margin = new Thickness(16), Content = step1 };

        var generation = CreateGenerationForms();
        var generationSettings = generation.Initial;
        var imageError = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        var videoError = new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange };
        GenerationWorkflowPicker(dialog, generation.Image, imageError);
        GenerationWorkflowPicker(dialog, generation.Video, videoError);
        var nextGeneration = new Button { Tag = "setup-next-generation", Content = Local("保存并继续", "Save and continue"), IsDefault = true };
        var skipGeneration = new Button { Tag = "setup-skip-generation", Content = Local("跳过生成模型", "Skip generation models") };
        StackPanel? step2 = null;

        void ShowGeneration()
        {
            ai.Cancel();
            if (step2 == null)
            {
                var tabs = new TabControl
                {
                    Tag = "setup-generation-tabs",
                    Items =
                    {
                        new TabItem
                        {
                            Header = Local("图片", "Image"),
                            Content = new StackPanel { Spacing = 10, Children = { generation.Image.Content, imageError } }
                        },
                        new TabItem
                        {
                            Header = Local("视频", "Video"),
                            Content = new StackPanel { Spacing = 10, Children = { generation.Video.Content, videoError } }
                        }
                    }
                };
                step2 = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Local("步骤 2 / 3 · 生成模型（可选）", "Step 2 of 3 · Generation models (optional)"),
                            FontSize = 16, FontWeight = FontWeight.SemiBold
                        },
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = Local("可在此分别配置图片和视频生成模型，也可稍后在偏好设置中更改。",
                                "Configure image and video generation models separately now or change them later in Preferences.")
                        },
                        tabs, Row(nextGeneration, skipGeneration)
                    }
                };
            }
            dialog.Content = new ScrollViewer { Margin = new Thickness(16), Content = step2 };
        }

        bool speechBusy = false;
        var finish = new Button { Tag = "setup-finish", Content = Local("完成", "Finish"), IsDefault = true };
        var skipSpeech = new Button { Tag = "setup-skip", Content = Local("跳过", "Skip") };
        void SyncSpeech() => finish.IsEnabled = skipSpeech.IsEnabled = !speechBusy;
        StackPanel? step3 = null;
        void ShowSpeech()
        {
            ai.Cancel();
            if (step3 == null)
            {
                step3 = new StackPanel
                {
                    Spacing = 10,
                    Children =
                    {
                        new TextBlock
                        {
                            Text = Local("步骤 3 / 3 · Whisper 语音转写（可选）",
                                "Step 3 of 3 · Whisper transcription (optional)"),
                            FontSize = 16, FontWeight = FontWeight.SemiBold
                        },
                        new TextBlock
                        {
                            TextWrapping = TextWrapping.Wrap,
                            Text = Local("仅在点击下载后联网。语音在本机转写，AI 读取台词需另行授权。",
                                "Downloads start only on request. Transcription runs locally. Sharing transcripts with AI requires separate permission.")
                        },
                        SpeechSetup(dialog, busy => { speechBusy = busy; SyncSpeech(); }, SyncSpeech),
                        Row(finish, skipSpeech)
                    }
                };
                SyncSpeech();
            }
            dialog.Content = new ScrollViewer { Margin = new Thickness(16), Content = step3 };
        }
        next.Click += (_, _) =>
        {
            try
            {
                var settings = ai.Draft();
                ai.Save(settings);
                ShowGeneration();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        skipAi.Click += (_, _) => ShowGeneration();
        nextGeneration.Click += (_, _) =>
        {
            try
            {
                var settings = generationSettings with
                {
                    Image = generation.Image.Draft(),
                    Video = generation.Video.Draft()
                };
                if (settings != generationSettings)
                {
                    GenerationStore.Validate(settings);
                    if (!App.Smoke) GenerationStore.Save(OakPaths.Current, settings);
                    generationSettings = settings;
                }
                ShowSpeech();
            }
            catch (Exception ex) { imageError.Text = videoError.Text = ex.Message; }
        };
        skipGeneration.Click += (_, _) => ShowSpeech();
        void Complete()
        {
            if (speechBusy) return;
            DismissAssistantSetup();
            dialog.Close();
        }
        finish.Click += (_, _) => Complete();
        skipSpeech.Click += (_, _) => Complete();
        dialog.Closed += (_, _) => ai.Cancel();
        _ = dialog.ShowDialog(this);
    }
}
