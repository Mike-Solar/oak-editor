using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Input;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Styling;
using Avalonia.Themes.Fluent;
using Avalonia.Threading;
using Avalonia.Wayland;
using Oak.Application;
using Quercus;

internal sealed class App : Avalonia.Application
{
    public static int Main(string[] args) =>
        AppBuilder.Configure<App>().UseWayland().UseSkia().UseHarfBuzz().StartWithClassicDesktopLifetime(args);

    public override void Initialize()
    {
        RequestedThemeVariant = ThemeVariant.Dark;
        Styles.Add(new FluentTheme());
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is not IClassicDesktopStyleApplicationLifetime desktop)
        {
            base.OnFrameworkInitializationCompleted();
            return;
        }
        var window = new Workspace();
        desktop.MainWindow = window;
        if (desktop.Args is ["--smoke", var media])
            window.Opened += (_, _) => DispatcherTimer.RunOnce(() =>
            {
                try { if (media == "recover") window.VerifyRecovery(); else window.Verify(media); }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); return; }
                Console.WriteLine("OAK_EDITOR_OK");
                desktop.Shutdown();
            }, TimeSpan.FromMilliseconds(600));
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed class Workspace : Window
{
    private static string DataDirectory()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathFullyQualified(path) ? path : throw new IOException("无法确定应用数据目录");
    }

    private readonly string recovery = Path.Combine(
        DataDirectory(), "oak-nativeaot", "recovery");
    private readonly TextBlock status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly StackPanel body = new() { Spacing = 14 };
    private readonly StackPanel rows = new() { Spacing = 6 };
    private readonly TextBox title = new() { Text = "序列 1", MinWidth = 180 };
    private readonly TextBox width = new() { Text = "1920", Width = 86 };
    private readonly TextBox height = new() { Text = "1080", Width = 86 };
    private readonly TextBox numerator = new() { Text = "30", Width = 90 };
    private readonly TextBox denominator = new() { Text = "1", Width = 80 };
    private readonly CheckBox interlaced = new() { Content = "隔行扫描" };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Button undo, redo, apply;
    private ProjectDocument document = null!;
    private ulong? selection;
    private Sequence? selected;
    private bool picking;

    public Workspace()
    {
        Title = "Oak   /   工程";
        Width = 1040;
        Height = 680;
        MinWidth = 880;
        MinHeight = 480;
        undo = ActionButton("撤销", () => Change(() => document.Undo()), "Ctrl+Z");
        redo = ActionButton("重做", () => Change(() => document.Redo()), "Ctrl+Shift+Z");
        apply = ActionButton("应用属性", Apply);
        var shell = new DockPanel { Margin = new Thickness(28) };
        DockPanel.SetDock(status, Dock.Bottom);
        shell.Children.Add(status);
        shell.Children.Add(new ScrollViewer { Content = body });
        Content = shell;
        body.Children.Add(new TextBlock { Text = "Oak", FontSize = 32 });
        body.Children.Add(Row(ActionButton("新建工程", () => Begin(EditorSession.Create())),
            ActionButton("打开 .ove 副本", () => Pick(Operation.Open))));
        Try(() =>
        {
            foreach (var id in RecoveryJournal.Find(recovery))
                body.Children.Add(ActionButton($"恢复工程   {id:N}", () => Begin(RecoveryJournal.Recover(recovery, id))));
        });
        timer.Tick += (_, _) => Try(() =>
        {
            if (document?.Tick() == true) status.Text = $"已自动备份   {DateTime.Now:HH:mm:ss}";
        });
        Closing += (_, e) =>
        {
            if (picking) { e.Cancel = true; return; }
            if (document == null) return;
            try
            {
                EnsureApplied();
                document.Flush();
            }
            catch (Exception error) { status.Text = error.Message; e.Cancel = true; }
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            try { document?.Dispose(); }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
        };
    }

    private void Try(Action action)
    {
        try { action(); }
        catch (Exception error) { status.Text = error.Message; }
    }

    private Button ActionButton(string label, Action action, string? shortcut = null)
    {
        var button = new Button { Content = label };
        if (shortcut != null) ToolTip.SetTip(button, shortcut);
        button.Click += (_, _) => Try(action);
        return button;
    }

    private static StackPanel Row(params Control[] controls)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        foreach (var control in controls) panel.Children.Add(control);
        return panel;
    }

    private static StackPanel Field(string label, Control input) =>
        new() { Spacing = 5, Children = { new TextBlock { Text = label }, input } };

    private void Begin(EditorSession session)
    {
        document = new(session, recovery);
        body.Children.Clear();
        body.Children.Add(Row(ActionButton("导入素材", () => Pick(Operation.Import), "Ctrl+I"),
            ActionButton("另存副本", () => Pick(Operation.Save), "Ctrl+Shift+S"), undo, redo));
        body.Children.Add(new TextBlock { Text = "序列属性", FontSize = 22 });
        body.Children.Add(Row(Field("名称", title), Field("宽度", width), Field("高度", height),
            Field("帧率分子", numerator), Field("帧率分母", denominator), interlaced));
        body.Children.Add(Row(ActionButton("新建序列", Create), apply, ActionButton("放弃输入", () => Fill(selected))));
        body.Children.Add(new Separator());
        body.Children.Add(rows);
        status.Text = "工作副本   ·   原工程保持不变";
        Refresh();
        timer.Start();
    }

    private void Refresh()
    {
        undo.IsEnabled = EditHistory.CanUndo;
        redo.IsEnabled = EditHistory.CanRedo;
        rows.Children.Clear();
        var sequences = document.Sequences;
        Fill(sequences.FirstOrDefault(seq => seq.Id == selection) is { Name: not null } found ? found : null);
        foreach (var seq in sequences)
        {
            var button = ActionButton($"{seq.Name}    {seq.Width} × {seq.Height}    {seq.FrameRate.Numerator}/{seq.FrameRate.Denominator} fps", () =>
            {
                EnsureApplied();
                Fill(seq);
                status.Text = $"编辑序列   {seq.Name}";
            });
            rows.Children.Add(button);
        }
        foreach (var path in document.Media)
        {
            var label = new TextBlock { Text = Path.GetFileName(path) };
            ToolTip.SetTip(label, path);
            rows.Children.Add(label);
        }
        if (EditHistory.Position > 0)
            rows.Children.Add(new TextBlock { Text = $"历史   {EditHistory.Position} / {EditHistory.Count}    {EditHistory.Name(EditHistory.Position - 1)}" });
    }

    private static readonly Sequence DefaultFormat = new(0, "序列 1", 1920, 1080, new Rational(30, 1));

    private void Fill(Sequence? value)
    {
        selected = value;
        selection = value?.Id;
        var seq = value ?? DefaultFormat;
        title.Text = seq.Name;
        width.Text = seq.Width.ToString();
        height.Text = seq.Height.ToString();
        numerator.Text = seq.FrameRate.Numerator.ToString();
        denominator.Text = seq.FrameRate.Denominator.ToString();
        interlaced.IsChecked = seq.Interlaced;
        apply.IsEnabled = value.HasValue;
    }

    private void EnsureApplied()
    {
        var seq = selected ?? DefaultFormat;
        if (title.Text != seq.Name || width.Text != seq.Width.ToString() || height.Text != seq.Height.ToString() ||
            numerator.Text != seq.FrameRate.Numerator.ToString() || denominator.Text != seq.FrameRate.Denominator.ToString() ||
            interlaced.IsChecked != seq.Interlaced)
            throw new InvalidOperationException("请先应用属性、新建序列或放弃输入");
    }

    private void Change(Action command, bool fromForm = false)
    {
        if (!fromForm) EnsureApplied();
        try { command(); }
        catch (EditException)
        {
            Refresh();
            throw;
        }
        status.Text = "更改已应用";
        Refresh();
    }

    private Sequence Format() => new(selected?.Id ?? 0, title.Text?.Trim() ?? "",
        int.Parse(width.Text!), int.Parse(height.Text!), new Rational(int.Parse(numerator.Text!),
        int.Parse(denominator.Text!)), interlaced.IsChecked == true);

    private void Create()
    {
        var f = Format();
        Change(() => selection = document.Create(f), true);
    }

    private void Apply() => Change(() => document.Apply(Format()), true);

    private enum Operation { Open, Save, Import }

    private async void Pick(Operation op)
    {
        if (picking) return;
        picking = true;
        body.IsEnabled = false;
        try
        {
            if (op != Operation.Open) EnsureApplied();
            var ove = new FilePickerFileType("Oak") { Patterns = ["*.ove"] };
            using var item = op == Operation.Save
                ? await StorageProvider.SaveFilePickerAsync(new() { Title = "另存副本（请选择新文件）", DefaultExtension = "ove", FileTypeChoices = [ove] })
                : (await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false,
                    FileTypeFilter = op == Operation.Open ? [ove] : null })).FirstOrDefault();
            if (item != null) FileAction(op, item.TryGetLocalPath() ?? throw new IOException("需要本地路径"));
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; body.IsEnabled = true; }
    }

    private void FileAction(Operation op, string path)
    {
        switch (op)
        {
            case Operation.Open: Begin(EditorSession.RestoreOve(File.ReadAllBytes(path))); break;
            case Operation.Import:
                Change(() => document.Import(path));
                status.Text = $"已导入   {Path.GetFileName(path)}";
                break;
            case Operation.Save:
                EnsureApplied();
                document.SaveCopy(path);
                status.Text = $"已另存   {path}";
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || picking || document == null) return;
        const KeyModifiers ctrl = KeyModifiers.Control;
        switch (e.KeyModifiers, e.Key)
        {
            case (ctrl, Key.I): Pick(Operation.Import); break;
            case (ctrl | KeyModifiers.Shift, Key.S): Pick(Operation.Save); break;
            case (ctrl, Key.Z) when undo.IsEnabled: Try(() => Change(() => document.Undo())); break;
            case (ctrl | KeyModifiers.Shift, Key.Z) when redo.IsEnabled: Try(() => Change(() => document.Redo())); break;
            default: return;
        }
        e.Handled = true;
    }

    internal void Verify(string media)
    {
        Begin(EditorSession.Create());
        Create();
        if (rows.Children.Count < 1) throw new Exception("Missing controls");
        if (!apply.IsEnabled) throw new Exception("Selection");
        width.Text = "1280";
        try { EnsureApplied(); throw new Exception("Uncommitted draft"); }
        catch (InvalidOperationException) { }
        Apply();
        if (!undo.IsEnabled || document.Sequences.Single().Width != 1280) throw new Exception("Apply");
        Change(() => document.Undo());
        if (document.Sequences.Single().Width != 1920 || width.Text != "1920" || !redo.IsEnabled) throw new Exception("Undo");
        Change(() => document.Redo());
        FileAction(Operation.Import, media);
        if (!document.Flush()) throw new Exception("Flush");
        string path = Path.Combine(recovery, $"测试-{Guid.NewGuid():N}.ove");
        try
        {
            FileAction(Operation.Save, path);
            using var copy = EditorSession.RestoreOve(File.ReadAllBytes(path));
            using var restored = RecoveryJournal.Recover(recovery, document.Id);
            if (!copy.FootagePaths().Contains(media) || copy.VideoSequences().Single().Width != 1280 || restored.VideoSequences().Single().Width != 1280)
                throw new Exception("Restore");
        }
        finally { File.Delete(path); }
        title.Text = "关窗前";
        Create();
    }

    internal void VerifyRecovery()
    {
        Begin(RecoveryJournal.Recover(recovery, RecoveryJournal.Find(recovery).Single()));
        if (!document.Sequences.Any(seq => seq.Name == "关窗前") || EditHistory.CanUndo)
            throw new Exception("Last edit not restored or history leaked");
    }
}
