using Avalonia.Platform.Storage;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Oak.Application;

internal sealed partial class Workspace
{
    private static string SettingsFile => Path.Combine(OakPaths.Current.Config, "preferences.json");
    private EditorPreferences preferences = App.Defaults;

    /// <summary>The selected language is applied before constructing controls at the next launch.</summary>
    private void Preferences(bool proxies, bool audioTab = false, bool aiTab = false)
    {
        string T(string key, string zh, string en) => Labels.Translate(key, Local(zh, en));
        var packs = new LanguagePacks(App.Smoke ? [] : LanguagePacks.Directories(), preferences.Language);
        var codes = new[] { "" }.Concat(packs.Codes).ToArray();
        var language = new ComboBox
        {
            ItemsSource = codes.Select(code => code == "" ? Local("跟随系统", "System default") : packs.Name(code)).ToArray(),
            SelectedIndex = Math.Max(0, Array.IndexOf(codes, preferences.Language))
        };
        var grid = new CheckBox { Content = Labels.GridView, IsChecked = preferences.Grid };
        var checkUpdates = new CheckBox { Content = T("preferences.check_updates", "启动时检查更新", "Check for updates on startup"),
            IsChecked = preferences.CheckUpdates };
        var general = new StackPanel { Spacing = 10, Margin = new Thickness(12), Children = {
            Field(T("preferences.language", "语言", "Language"), language),
            new TextBlock { Text = Local("语言更改将在重启后生效。自定义 YAML 语言包目录", "Restart to apply language changes. Personal YAML directory") },
            new SelectableTextBlock { Text = LanguagePacks.PersonalDirectory, TextWrapping = Avalonia.Media.TextWrapping.Wrap },
            grid, checkUpdates } };
        var size = new ComboBox
        {
            ItemsSource = new[] { T("proxydialog.resolution.custom", "自定义尺寸", "Custom size"),
                T("proxydialog.resolution.half", "原始尺寸的 1/2", "Half"),
                T("proxydialog.resolution.quarter", "原始尺寸的 1/4", "Quarter"),
                T("proxydialog.resolution.eighth", "原始尺寸的 1/8", "Eighth") },
            SelectedIndex = Array.IndexOf(new[] { 1, 2, 4, 8 }, preferences.Divider)
        };
        static NumericUpDown Number(int value, int min, int max, int step) => new()
            { Minimum = min, Maximum = max, Value = value, Increment = step, Width = 135, FormatString = "0" };
        var w = Number(preferences.Width, 16, 8192, 2);
        var h = Number(preferences.Height, 16, 8192, 2);
        var crf = Number(preferences.Crf, 0, 51, 1);
        w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        size.SelectionChanged += (_, _) => w.IsEnabled = h.IsEnabled = size.SelectedIndex == 0;
        var audio = new CheckBox { Content = Local("包含音频", "Include audio"), IsChecked = preferences.Audio };
        var use = new CheckBox { Content = Local("生成后自动启用代理", "Enable newly generated proxies"), IsChecked = preferences.EnableGenerated };
        var previewProxy = new CheckBox { Content = T("preferences.proxy.enable", "使用代理媒体", "Use proxy media"),
            IsChecked = preferences.UseProxyMedia };
        var proxy = new StackPanel { Spacing = 8, Margin = new Thickness(12), Children = {
            previewProxy,
            Field(T("proxydialog.resolution", "代理分辨率", "Proxy resolution"), size),
            Row(Field(T("proxydialog.width", "宽度", "Width"), w), Field(T("proxydialog.height", "高度", "Height"), h)),
            Field(T("proxydialog.crf", "质量 CRF", "CRF"), crf), audio, use,
            new TextBlock { Text = Local("仅影响之后生成的代理。自定义宽高必须为偶数。", "Applies to future proxies. Custom dimensions must be even.") } } };
        var keyboard = KeyboardPreferences();
        var devices = AudioPreferences();
        var save = new Button { Content = Labels.Apply };
        var dialog = new Window { Width = 550, Height = 500, Title = T("preferences.title", "偏好设置", "Preferences"),
            WindowStartupLocation = WindowStartupLocation.CenterOwner };
        var error = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var ai = AiPreferences(dialog, save, error);
        var depth = new ComboBox { Tag = "display-depth",
            ItemsSource = new[] { T("preferences.bit_depth.10bit", "10 位", "10-bit"),
                T("preferences.bit_depth.8bit", "8 位", "8-bit") },
            SelectedIndex = WindowBackend.SdrOnly || preferences.DisplayBits == 8 ? 1 : 0,
            IsEnabled = !WindowBackend.SdrOnly };
        bool canMap = WindowBackend.SdrOnly && DisplayPolicy.UseProfile(DisplayPolicy.Host, Quercus.DisplayProfile.WindowsAcm, true);
        var useIcc = new CheckBox { IsChecked = preferences.UseDisplayProfile, IsEnabled = canMap,
            Content = canMap ? T("preferences.color.enable", "使用显示器 ICC 配置", "Use display ICC profile")
                : Local("显示器色彩由系统管理", "The system manages display color") };
        var iccPath = new TextBox { Text = preferences.DisplayProfilePath,
            PlaceholderText = Local("留空自动选择当前显示器的配置", "Leave blank for the current monitor profile"),
            IsEnabled = canMap && preferences.UseDisplayProfile };
        var browseIcc = new Button { Content = T("preferences.color.browse", "浏览…", "Browse…"),
            IsEnabled = iccPath.IsEnabled };
        useIcc.IsCheckedChanged += (_, _) => browseIcc.IsEnabled = iccPath.IsEnabled = canMap && useIcc.IsChecked == true;
        var render = new TabItem { Header = T("preferences.section.render", "渲染", "Rendering"),
            Content = new StackPanel { Spacing = 10, Margin = new Thickness(12), Children = {
                useIcc, Field(T("preferences.color.custom", "自定义 ICC 配置", "Custom ICC profile"), iccPath), browseIcc,
                Field(T("preferences.bit_depth.label", "显示位深", "Display bit depth"), depth),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = WindowBackend.SdrOnly
                    ? Local("当前桌面后端仅支持 8 位 SDR。", "This desktop backend only supports 8-bit SDR.")
                    : Local("10 位模式根据画面和设备选择 HDR 或 SDR。8 位兼容模式将 HDR 映射到 SDR。设置在重启后生效。",
                        "10-bit mode follows the frame and display. 8-bit compatibility mode maps HDR to SDR. Restart to apply.") }
            } } };
        var cacheRoot = new TextBox { Text = preferences.CacheRoot, PlaceholderText = OakPaths.Current.Cache };
        var browse = new Button { Content = T("preferences.cache.browse", "浏览", "Browse") };
        var cache = new TabItem { Header = T("preferences.section.cache", "缓存", "Cache"),
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = {
                Field(T("preferences.cache.dir", "磁盘缓存目录", "Disk cache directory"), cacheRoot), browse,
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Local(
                    "用于新代理和序列预览缓存。留空使用默认目录。项目指定的缓存目录优先。",
                    "For new proxies and sequence previews. Clear to restore the default. Project cache settings take precedence.") }
            } } };
        var snapshot = Number(preferences.SnapshotSeconds, 0, 86400, 10);
        var transition = new NumericUpDown { Width = 135, Minimum = 0, Maximum = 60, Increment = 0.5m,
            Value = preferences.TransitionSeconds, FormatString = "0.0##" };
        var backend = new ComboBox { Tag = "library-backend", ItemsSource = new[] { "SQLite", "PostgreSQL" },
            SelectedIndex = preferences.StartWithPostgres ? 1 : 0 };
        var bookmark = new TextBox { Tag = "pg-bookmark", Text = preferences.PostgresBookmark,
            IsEnabled = preferences.StartWithPostgres, PlaceholderText = "postgresql://user@host/database" };
        backend.SelectionChanged += (_, _) => bookmark.IsEnabled = backend.SelectedIndex == 1;
        var project = new TabItem { Header = T("preferences.section.project", "项目", "Project"),
            Content = new StackPanel { Margin = new Thickness(12), Spacing = 10, Children = {
                Field(T("preferences.storage.backend", "项目库后端", "Library storage backend"), backend),
                Field(T("preferences.storage.pg_url", "PostgreSQL 地址", "PostgreSQL address"), bookmark),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Local(
                    "下次启动时使用。可留空，或仅保存不含密码的地址。连接时再输入密码。",
                    "Applies at next launch. Optionally save an address without a password. Enter the password when connecting.") },
                Field(T("preferences.transition.default", "默认转场时长（秒）", "Default transition length in seconds"), transition),
                Field(T("preferences.snapshot.interval", "项目库快照间隔（秒）", "Library snapshot interval in seconds"), snapshot),
                new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap, Text = Local(
                    "设为 0 时，每次向项目库保存更改都会生成快照。此设置不影响 20 秒自动保存间隔。",
                    "Zero takes a snapshot on every changed library save. Autosave still runs every 20 seconds.") }
            } } };
        var tabs = new TabControl { Tag = "preferences-tabs", Items = {
            new TabItem { Header = T("preferences.section.general", "常规", "General"), Content = general },
            new TabItem { Header = T("preferences.section.proxy", "代理", "Proxy"), Content = proxy }, keyboard.Tab, devices.Tab, render, cache, project, ai.Tab },
            SelectedIndex = aiTab ? 7 : audioTab ? 3 : proxies ? 1 : 0 };
        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var footer = new StackPanel { Spacing = 8, Children = { error, Row(save, cancel) } };
        DockPanel.SetDock(footer, Dock.Bottom);
        dialog.Content = new DockPanel { Margin = new Thickness(12),
            Children = { footer, new ScrollViewer { Content = tabs } } };
        browseIcc.Click += async (_, _) =>
        {
            try
            {
                using var file = (await dialog.StorageProvider.OpenFilePickerAsync(new()
                {
                    FileTypeFilter = [new FilePickerFileType("ICC") { Patterns = ["*.icc", "*.icm", "*.ICC", "*.ICM"] }]
                })).FirstOrDefault();
                if (file != null) iccPath.Text = file.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        browse.Click += async (_, _) =>
        {
            try
            {
                using var folder = (await dialog.StorageProvider.OpenFolderPickerAsync(new())).FirstOrDefault();
                if (folder != null) cacheRoot.Text = folder.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        cancel.Click += (_, _) => dialog.Close();
        dialog.Closed += (_, _) => ai.Cancel();
        save.Click += (_, _) =>
        {
            try
            {
                static int Read(NumericUpDown field) => field.Value is decimal n && decimal.Truncate(n) == n
                    ? (int)n : throw new ArgumentException(Local("请输入整数", "Enter whole numbers"));
                var nextAi = ai.Draft();
                ai.Validate();
                var next = new EditorPreferences(codes[language.SelectedIndex], Read(w), Read(h), 1 << size.SelectedIndex,
                    Read(crf), audio.IsChecked == true, use.IsChecked == true, grid.IsChecked == true, preferences.Light,
                    devices.Output(), devices.Input(), checkUpdates.IsChecked == true,
                    WindowBackend.SdrOnly ? preferences.DisplayBits : depth.SelectedIndex == 1 ? 8 : 10,
                    previewProxy.IsChecked == true, cacheRoot.Text ?? "", Read(snapshot),
                    transition.Value ?? throw new ArgumentException(Labels.NoData),
                    useIcc.IsChecked == true, iccPath.Text ?? "", backend.SelectedIndex == 1, bookmark.Text ?? "");
                if (canMap && next.UseDisplayProfile && next.DisplayProfilePath.Length != 0 &&
                    (next.DisplayProfilePath != preferences.DisplayProfilePath || !preferences.UseDisplayProfile))
                    Quercus.DisplayProfile.Open(next.DisplayProfilePath).Dispose();
                if (next.CacheRoot != preferences.CacheRoot) _ = next.CacheDirectory;
                if (App.Smoke) next.Validate();
                else next.Save(SettingsFile);
                ai.Save(nextAi);
                keyboard.Apply();
                if (next.OutputDevice != preferences.OutputDevice || next.InputDevice != preferences.InputDevice)
                    transport.ResetDevices();
                ApplyPreviewDefaults(next);
                if (document != null) SetBrowser(next.Grid);
                dialog.Close();
            }
            catch (Exception ex) { error.Text = ex.Message; }
        };
        _ = dialog.ShowDialog(this);
    }

    private void SetLightTheme(bool light)
    {
        var next = preferences with { Light = light };
        if (!App.Smoke) next.Save(SettingsFile);
        preferences = App.Defaults = next;
        Avalonia.Application.Current!.RequestedThemeVariant = light
            ? Avalonia.Styling.ThemeVariant.Light : Avalonia.Styling.ThemeVariant.Dark;
        foreach (var panel in new[] { left, center, right, lower }) panel.ApplyTheme();
        sourceViewer.ApplyTheme();
        sequenceViewer.ApplyTheme();
        timeline.RefreshRulerTheme();
        ApplyGraphTheme();
        ApplyAssistantTheme(light);
        meter.ApplyTheme();
        DrawBrowser();
    }

    internal static EditorPreferences ReadDefaults() => EditorPreferences.Read(SettingsFile);
}
