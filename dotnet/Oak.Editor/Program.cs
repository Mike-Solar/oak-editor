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
            window.Opened += (_, _) => DispatcherTimer.RunOnce(async () =>
            {
                try
                {
                    if (media == "recover") window.VerifyRecovery();
                    else if (media == "library") await window.VerifyLibrary();
                    else await window.Verify(media);
                }
                catch (Exception error) { Console.Error.WriteLine(error); desktop.Shutdown(1); return; }
                Console.WriteLine("OAK_EDITOR_OK");
                desktop.Shutdown();
            }, TimeSpan.FromMilliseconds(600));
        base.OnFrameworkInitializationCompleted();
    }
}

internal sealed partial class Workspace : Window
{
    private static string DataDirectory()
    {
        var path = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolderOption.DoNotVerify);
        return Path.IsPathFullyQualified(path) ? path : throw new IOException(Labels.NoData);
    }

    private readonly string recovery = Path.Combine(
        DataDirectory(), "oak-nativeaot", "recovery");
    private readonly TextBlock status = new() { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
    private readonly StackPanel body = new() { Spacing = 14 };
    private readonly PreviewTransport transport = new();
    private readonly Viewer sourceViewer, sequenceViewer;
    private readonly StackPanel rows = new() { Spacing = 6 };
    private readonly TextBox title = new() { Text = Labels.SequenceName, MinWidth = 180 };
    private readonly TextBox width = new() { Text = "1920", Width = 86 };
    private readonly TextBox height = new() { Text = "1080", Width = 86 };
    private readonly TextBox numerator = new() { Text = "30", Width = 90 };
    private readonly TextBox denominator = new() { Text = "1", Width = 80 };
    private readonly CheckBox interlaced = new() { Content = Labels.Interlaced };
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromSeconds(2) };
    private readonly Button undo, redo, apply;
    private readonly Menu menu = new();
    private readonly MenuItem undoItem, redoItem;
    private ProjectDocument document = null!;
    private ulong? selection;
    private Sequence? selected;
    private bool picking;
    private readonly StackPanel projects = new() { Spacing = 6 };
    private LibrarySnapshot? library;
    private CancellationTokenSource? copying;

    public Workspace()
    {
        Title = Labels.WindowTitle;
        sourceViewer = new Viewer(transport, Labels.Source, error => status.Text = error);
        sequenceViewer = new Viewer(transport, Labels.Timeline, error => status.Text = error, scopes: true);
        Width = 1600;
        Height = 900;
        MinWidth = 880;
        MinHeight = 480;
        undo = ActionButton(Labels.Undo, () => Change(() => document.Undo()), "Ctrl+Z");
        redo = ActionButton(Labels.Redo, () => Change(() => document.Redo()), "Ctrl+Shift+Z");
        apply = ActionButton(Labels.Apply, Apply);
        undoItem = Item(Labels.Undo, () => Change(() => document.Undo()), "Ctrl+Z");
        redoItem = Item(Labels.Redo, () => Change(() => document.Redo()), "Ctrl+Shift+Z");
        var shell = new DockPanel { Margin = new Thickness(4), Background = Avalonia.Media.Brush.Parse("#181818") };
        DockPanel.SetDock(menu, Dock.Top);
        shell.Children.Add(menu);
        UpdateMenu();
        DockPanel.SetDock(status, Dock.Bottom);
        shell.Children.Add(status);
        shellBody.Children.Add(new ScrollViewer { Content = body, Margin = new Thickness(24) });
        shell.Children.Add(shellBody);
        Content = shell;
        body.Children.Add(new TextBlock { Text = "Oak", FontSize = 32 });
        body.Children.Add(Row(ActionButton(Labels.NewProject, () => Begin(EditorSession.Create()), "Ctrl+N"),
            ActionButton(Labels.Open, () => Pick(Operation.Open), "Ctrl+O"),
            ActionButton(Labels.Library, () => Pick(Operation.Library), "Ctrl+L")));
        body.Children.Add(projects);
        Try(() =>
        {
            foreach (var id in RecoveryJournal.Find(recovery))
                body.Children.Add(ActionButton($"{Labels.Recover}   {id:N}", () => Begin(RecoveryJournal.Recover(recovery, id))));
        });
        timer.Tick += (_, _) => Try(() =>
        {
            if (document?.Tick() == true) status.Text = $"{Labels.AutoSave}   {DateTime.Now:HH:mm:ss}";
        });
        Closing += (_, e) =>
        {
            if (picking) { copying?.Cancel(); e.Cancel = true; return; }
            if (document == null) return;
            try
            {
                EnsureApplied();
                transport.Stop();
                document.Flush();
            }
            catch (Exception error) { status.Text = error.Message; e.Cancel = true; }
        };
        Closed += (_, _) =>
        {
            timer.Stop();
            try { transport.Dispose(); }
            catch (Exception error) { Console.Error.WriteLine(error.Message); }
            sourceViewer.Clear();
            sequenceViewer.Clear();
            ReleaseLibrary();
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

    private MenuItem Item(string caption, Action action, string? shortcut = null)
    {
        var item = new MenuItem { Header = caption };
        if (shortcut != null) item.InputGesture = KeyGesture.Parse(shortcut);
        item.Click += (_, _) => Try(action);
        return item;
    }

    private void UpdateMenu()
    {
        menu.Items.Clear();
        var file = new MenuItem { Header = Labels.FileMenu };
        if (document == null)
        {
            file.Items.Add(Item(Labels.NewProject, () => Begin(EditorSession.Create()), "Ctrl+N"));
            file.Items.Add(Item(Labels.Open, () => Pick(Operation.Open), "Ctrl+O"));
            file.Items.Add(Item(Labels.Library, () => Pick(Operation.Library), "Ctrl+L"));
        }
        else
        {
            file.Items.Add(Item(Labels.Import, () => Pick(Operation.Import), "Ctrl+I"));
            file.Items.Add(Item(Labels.SaveCopy, () => Pick(Operation.Save), "Ctrl+Shift+S"));
        }
        file.Items.Add(new Separator());
        file.Items.Add(Item(Labels.Close, Close));
        menu.Items.Add(file);
        if (document != null)
        {
            var edit = new MenuItem { Header = Labels.EditMenu };
            edit.Items.Add(undoItem);
            edit.Items.Add(redoItem);
            menu.Items.Add(edit);
        }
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
        ReleaseLibrary();
        UpdateMenu();
        BuildLayout();
        status.Text = Labels.WorkingCopy;
        Refresh();
        timer.Start();
    }

    private void Refresh()
    {
        undoItem.IsEnabled = undo.IsEnabled = EditHistory.CanUndo;
        redoItem.IsEnabled = redo.IsEnabled = EditHistory.CanRedo;
        rows.Children.Clear();
        var sequences = document.Sequences;
        selection ??= sequences.FirstOrDefault().Name != null ? sequences[0].Id : null;
        Fill(sequences.FirstOrDefault(seq => seq.Id == selection) is { Name: not null } found ? found : null);
        foreach (var seq in sequences)
        {
            var button = ActionButton($"{seq.Name}    {seq.Width} × {seq.Height}    {seq.FrameRate.Numerator}/{seq.FrameRate.Denominator} fps", () =>
            {
                EnsureApplied();
                Fill(seq);
                status.Text = $"{Labels.Editing}   {seq.Name}";
            });
            rows.Children.Add(button);
        }
        var sources = document.Sources;
        if (!sources.Any(item => item.Id == sourceViewer.Id)) sourceViewer.Clear();
        foreach (var item in sources)
        {
            var open = ActionButton(Path.GetFileName(item.Path), () => ShowSource(item));
            ToolTip.SetTip(open, item.Path);
            open.IsEnabled = item.Width > 0 || item.HasAudio;
            var append = ActionButton(item.HasAudio ? item.Width > 0 ? Labels.AppendLinked : Labels.AppendAudio : Labels.Append, () => AppendMedia(item));
            append.IsEnabled = open.IsEnabled && selected != null;
            rows.Children.Add(Row(open, append));
        }
        UpdateHistory();
    }

    private void ShowSource(Footage item)
    {
        left.Select(0);
        sourceViewer.Load(document, item.Id, item.Width, item.Height, item.Width > 0 ? item.Rate : new Rational(30, 1),
            item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length, item.HasAudio);
    }

    private void AppendMedia(Footage item)
    {
        var seq = selected ?? throw new InvalidOperationException(Labels.Select);
        long start = FrameTime.Count(document.Length(seq.Id), seq.FrameRate);
        long count = FrameTime.Count(item.Width > 0 ? FrameTime.SourceLength(item.Length, item.Rate) : item.Length, seq.FrameRate);
        if (count == 0) throw new InvalidDataException("Unknown media duration");
        Change(() => document.Append(seq.Id, item, start, checked(start + count)));
        sequenceViewer.Seek(start);
    }

    private static readonly Sequence DefaultFormat = new(0, Labels.SequenceName, 1920, 1080, new Rational(30, 1));

    private void Fill(Sequence? value)
    {
        selected = value;
        selection = value?.Id;
        var seq = value ?? DefaultFormat;
        // A field's local undo history must not reach into a different sequence.
        TextBox[] fields = [title, width, height, numerator, denominator];
        foreach (var field in fields) field.IsUndoEnabled = false;
        title.Text = seq.Name;
        width.Text = seq.Width.ToString();
        height.Text = seq.Height.ToString();
        numerator.Text = seq.FrameRate.Numerator.ToString();
        denominator.Text = seq.FrameRate.Denominator.ToString();
        foreach (var field in fields) field.IsUndoEnabled = true;
        interlaced.IsChecked = seq.Interlaced;
        apply.IsEnabled = value.HasValue;
        var length = value.HasValue ? document.Length(seq.Id) : default;
        timeline.Load(value, value.HasValue ? document.Tracks(seq.Id) : [], length);
        if (value.HasValue)
            sequenceViewer.Load(document, seq.Id, seq.Width, seq.Height, seq.FrameRate, length, true);
        else sequenceViewer.Clear();
    }

    private void EnsureApplied()
    {
        var seq = selected ?? DefaultFormat;
        if (title.Text != seq.Name || width.Text != seq.Width.ToString() || height.Text != seq.Height.ToString() ||
            numerator.Text != seq.FrameRate.Numerator.ToString() || denominator.Text != seq.FrameRate.Denominator.ToString() ||
            interlaced.IsChecked != seq.Interlaced)
            throw new InvalidOperationException(Labels.Pending);
    }

    private void Change(Action command, bool fromForm = false)
    {
        if (!fromForm) EnsureApplied();
        transport.Stop();
        try { command(); }
        catch (EditException)
        {
            Refresh();
            throw;
        }
        status.Text = Labels.Changed;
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

    private enum Operation { Open, Save, Import, Library }

    private void ReleaseLibrary()
    {
        projects.Children.Clear();
        try { library?.Dispose(); }
        catch (Exception error) { Console.Error.WriteLine(error.Message); }
        library = null;
    }

    private Task? opening;

    private async Task OpenEntry(LibrarySnapshot snapshot, int index)
    {
        if (picking || document != null) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        status.Text = Labels.Opening;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        copying = cancel;
        try
        {
            var bytes = await Task.Run(() => snapshot.ReadProject(index, cancel.Token), cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            Begin(EditorSession.RestoreOve(bytes));
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        catch (Exception error) { status.Text = error.Message; }
        finally
        {
            copying = null;
            picking = false;
            menu.IsEnabled = shellBody.IsEnabled = true;
        }
    }

    private async Task LoadLibrary(string path)
    {
        status.Text = Labels.Reading;
        using var cancel = new CancellationTokenSource(TimeSpan.FromMinutes(2));
        copying = cancel;
        try
        {
            var result = await LibrarySnapshot.CreateAsync(path, cancel.Token);
            if (cancel.IsCancellationRequested)
            {
                result.Dispose();
                cancel.Token.ThrowIfCancellationRequested();
            }
            ReleaseLibrary();
            library = result;
            projects.Children.Add(new TextBlock { Text = Path.GetFileName(path), FontSize = 20 });
            for (int i = 0; i < result.Projects.Count; i++)
            {
                int index = i;
                var entry = result.Projects[i];
                projects.Children.Add(ActionButton($"{entry.Name}    {entry.Uuid}", () => opening = OpenEntry(result, index)));
            }
            status.Text = result.Projects.Count == 0 ? Labels.Empty : Labels.WorkingCopy;
        }
        catch (OperationCanceledException) { status.Text = Labels.Cancelled; }
        finally { copying = null; }
    }

    private async void Pick(Operation op)
    {
        if (picking) return;
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            if (op is Operation.Save or Operation.Import) EnsureApplied();
            var ove = new FilePickerFileType("Oak") { Patterns = ["*.ove"] };
            using var item = op == Operation.Save
                ? await StorageProvider.SaveFilePickerAsync(new() { Title = Labels.ChooseNew, DefaultExtension = "ove", FileTypeChoices = [ove] })
                : (await StorageProvider.OpenFilePickerAsync(new() { AllowMultiple = false,
                    FileTypeFilter = op == Operation.Open ? [ove] : null })).FirstOrDefault();
            if (item == null) return;
            string path = item.TryGetLocalPath() ?? throw new IOException(Labels.LocalOnly);
            if (op == Operation.Library) await LoadLibrary(path);
            else FileAction(op, path);
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }

    private void FileAction(Operation op, string path)
    {
        switch (op)
        {
            case Operation.Open: Begin(EditorSession.RestoreOve(File.ReadAllBytes(path))); break;
            case Operation.Import:
                Change(() => document.Import(path));
                if (document.Sources.LastOrDefault(item => item.Path == path) is { Id: not 0 } source)
                    ShowSource(source);
                status.Text = $"{Labels.Imported}   {Path.GetFileName(path)}";
                break;
            case Operation.Save:
                EnsureApplied();
                document.SaveCopy(path);
                status.Text = $"{Labels.Saved}   {path}";
                break;
        }
    }

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Key == Key.Escape && copying != null)
        {
            copying.Cancel();
            e.Handled = true;
            return;
        }
        if (e.Handled || picking) return;
        const KeyModifiers ctrl = KeyModifiers.Control;
        if (document == null)
        {
            if (e.KeyModifiers != ctrl) return;
            if (e.Key == Key.N) Try(() => Begin(EditorSession.Create()));
            else if (e.Key == Key.L) Pick(Operation.Library);
            else if (e.Key == Key.O) Pick(Operation.Open);
            else return;
            e.Handled = true;
            return;
        }
        // An empty text undo stack must never fall through to project history.
        if (e.Key is Key.Z or Key.Y && (e.Source is TextBox || FocusManager?.GetFocusedElement() is TextBox))
            return;
        switch (e.KeyModifiers, e.Key)
        {
            case (ctrl, Key.I): Pick(Operation.Import); break;
            case (ctrl | KeyModifiers.Shift, Key.S): Pick(Operation.Save); break;
            case (ctrl, Key.Z) when undo.IsEnabled: Try(() => Change(() => document.Undo())); break;
            case (ctrl, Key.Y) when redo.IsEnabled:
            case (ctrl | KeyModifiers.Shift, Key.Z) when redo.IsEnabled: Try(() => Change(() => document.Redo())); break;
            default: return;
        }
        e.Handled = true;
    }

    private static void SendKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.Control)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers });
    }

    internal async Task Verify(string media)
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        if (Title != "Oak   /   Project" || menu.Items[0] is not MenuItem { Header: "File" })
            throw new Exception("English menu");
        SendKey(this, Key.N);
        Create();
        if (menu.Items.Count != 2 || undoItem.IsEnabled || rows.Children.Count < 1) throw new Exception("Missing controls");
        if (!apply.IsEnabled) throw new Exception("Selection");
        width.Text = "1280";
        try { EnsureApplied(); throw new Exception("Uncommitted draft"); }
        catch (InvalidOperationException) { }
        Apply();
        if (!undoItem.IsEnabled || !undo.IsEnabled || document.Sequences.Single().Width != 1280) throw new Exception("Apply");
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (shellBody.Bounds.Width < 1500 || sourceViewer.Bounds.Width >= sequenceViewer.Bounds.Width ||
            !title.IsEffectivelyVisible || timeline.Bounds.Width != shellBody.Bounds.Width)
            throw new Exception($"Workspace layout {shellBody.Bounds} {sourceViewer.Bounds} {sequenceViewer.Bounds} {timeline.Bounds}");
        timeline.Load(selected, [], new Rational(60, 1));
        if (timeline.CanvasWidth < 60 * 96) throw new Exception("Trailing gap lost");
        Fill(selected);
        if (!title.Focus()) throw new Exception("Text focus");
        SendKey(title, Key.Z);
        if (document.Sequences.Single().Width != 1280 || title.Text != Labels.SequenceName)
            throw new Exception("Field undo escaped");
        if (!apply.Focus()) throw new Exception("Command focus");
        SendKey(apply, Key.Z);
        if (document.Sequences.Single().Width != 1920 || width.Text != "1920" || !redo.IsEnabled) throw new Exception("Undo");
        SendKey(apply, Key.Z, KeyModifiers.Control | KeyModifiers.Shift);
        if (width.Text != "1280") throw new Exception("Redo shortcut");
        SendKey(apply, Key.Z);
        SendKey(apply, Key.Y);
        if (width.Text != "1280") throw new Exception("Redo alternate");
        undoItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (width.Text != "1920" || !redoItem.IsEnabled) throw new Exception("Menu undo");
        redoItem.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(MenuItem.ClickEvent));
        if (width.Text != "1280") throw new Exception("Menu redo");
        FileAction(Operation.Import, media);
        AppendMedia(document.Sources.Single());
        await Task.WhenAll(sourceViewer.Pending, sequenceViewer.Pending);
        sourceViewer.Seek(1);
        if (sourceViewer.Presented) throw new Exception("Stale frame accepted");
        sequenceViewer.Seek(1);
        await Task.WhenAll(sourceViewer.Pending, sequenceViewer.Pending);
        for (int i = 0; i < 150 && (!sourceViewer.Displayed || !sequenceViewer.Displayed); i++)
            await Task.Delay(40);
        if (!sourceViewer.Displayed || !sequenceViewer.Displayed)
            throw new Exception($"Missing viewer frame {status.Text}");
        if (sourceViewer.Position != 1 || sequenceViewer.Position != 1)
            throw new Exception("Seek did not advance");
        for (int i = 0; i < 40 && (!sourceViewer.Presented || !sequenceViewer.Presented); i++)
        {
            await Task.Delay(50);
            sourceViewer.RequestFeedback();
            sequenceViewer.RequestFeedback();
        }
        if (!sourceViewer.Presented || !sequenceViewer.Presented)
            throw new Exception("Missing KWin feedback");
        Console.WriteLine("BOTH_VIEWERS_PRESENTED");
        bool withAudio = Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private";
        if (timeline.BlockCount != (withAudio ? 2 : 1) || timeline.FrameAt(3.2) != 1 ||
            Math.Abs(timeline.Head - 3.2) > .01)
            throw new Exception($"Timeline mapping failed {timeline.BlockCount} {timeline.Head}");
        if (Environment.GetEnvironmentVariable("OAK_LAYOUT_CAPTURE") is string capture)
        {
            using var surface = new Avalonia.Media.Imaging.RenderTargetBitmap(new(1600, 900));
            surface.Render(this);
            using var file = new FileStream(capture, FileMode.CreateNew);
            surface.Save(file, Avalonia.Media.Imaging.PngBitmapEncoderOptions.Default);
        }
        new ScopeView().VerifySparseHistogram();
        for (int mode = 1; mode <= 3; mode++)
        {
            sequenceViewer.SelectView(mode);
            await sequenceViewer.Pending;
            // 1280 x 1080 fits at 427 x 360, without the side bars.
            if (sequenceViewer.ScopeSamples != 427 * 360 || sequenceViewer.Position != 1)
                throw new Exception($"Scope {mode} samples={sequenceViewer.ScopeSamples} {status.Text}");
        }
        sequenceViewer.SelectView(0);
        await sequenceViewer.Pending;
        for (int i = 0; i < 60 && !sequenceViewer.Presented; i++)
        {
            await Task.Delay(50);
            sequenceViewer.RequestFeedback();
        }
        if (!sequenceViewer.Presented) throw new Exception("Missing video after scopes");
        Console.WriteLine("SCOPES_OK");
        timeline.Zoom(2);
        if (Math.Abs(timeline.Head - 6.4) > .01 || timeline.FrameAt(6.4) != 1)
            throw new Exception("Zoom changed frame mapping");
        timeline.Zoom(.5);
        left.Select(1);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (!rows.IsEffectivelyVisible || sourceViewer.IsEffectivelyVisible) throw new Exception("Project tab");
        left.Select(0);
        await Dispatcher.UIThread.InvokeAsync(() => { }, DispatcherPriority.Background);
        if (rows.IsEffectivelyVisible || !sourceViewer.IsEffectivelyVisible) throw new Exception("Source tab");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
            await VerifyPlayback(Path.ChangeExtension(media, ".wav"));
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
        title.SelectAll();
        title.SelectedText = "序列 A";
        Apply();
        title.Text = "关窗前";
        Create();
        long position = EditHistory.Position;
        if (!title.Focus()) throw new Exception("Second sequence focus");
        SendKey(title, Key.Z);
        if (title.Text != "关窗前" || EditHistory.Position != position ||
            !document.Sequences.Any(seq => seq.Name == "序列 A"))
            throw new Exception("Text history crossed sequences");
        if (Environment.GetEnvironmentVariable("OAK_TEST_OUTPUT") == "private")
        {
            await Task.Delay(350);
            sourceViewer.Seek(0);
            sourceViewer.ClickPlay();
            for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
            if (sourceViewer.Position < 5 || transport.Active != sourceViewer || transport.Queued <= 0)
                throw new Exception("Expected active output at close");
            Console.WriteLine($"CLOSE_FRAME={transport.ClockFrame}");
        }
    }

    private async Task VerifyPlayback(string wave)
    {
        sourceViewer.Seek(0);
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
        if (sourceViewer.Position < 5 || transport.Active != sourceViewer)
            throw new Exception($"Source playback failed {status.Text}");
        sourceViewer.ClickPlay();
        long paused = sourceViewer.Position;
        await Task.Delay(350);
        if (transport.Active != null || transport.Queued != 0 || sourceViewer.Position != paused)
            throw new Exception("Pause did not clear output");
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position <= paused; i++) await Task.Delay(20);
        if (transport.Queued <= 0 || sourceViewer.Position <= paused) throw new Exception("Resume failed");
        sequenceViewer.SelectView(2);
        await sequenceViewer.Pending;
        if (sequenceViewer.ScopeSamples == 0 || transport.Active != sourceViewer || transport.Queued <= 0)
            throw new Exception("Scope switch stopped unrelated audio");
        sequenceViewer.SelectView(0);
        await sequenceViewer.Pending;
        left.Select(1);
        if (transport.Active != null || transport.Queued != 0) throw new Exception("Hidden viewer still playing");
        left.Select(0);
        sequenceViewer.Seek(0);
        sequenceViewer.ClickPlay();
        if (transport.Active != sequenceViewer) throw new Exception("Switch did not take ownership");
        var frames = new Dictionary<long, long>();
        var feedback = new HashSet<long>();
        long lag = 0;
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(6));
        while (!transport.Completion.IsCompleted)
        {
            frames[sequenceViewer.RequestedTag] = sequenceViewer.Position;
            long tag = sequenceViewer.PresentedTag;
            if (frames.TryGetValue(tag, out long shown) && feedback.Add(tag))
                lag = Math.Max(lag, Math.Abs(transport.ClockFrame - shown));
            await Task.Delay(5, deadline.Token);
        }
        await transport.Completion;
        await sequenceViewer.Pending;
        Console.WriteLine($"AV_FEEDBACK distinct={feedback.Count} max_observed_lag_frames={lag}");
        if (feedback.Count < 20 || lag > 5) throw new Exception("Sequence did not follow audio clock");
        if (transport.Queued != 0 || transport.Active != null || sequenceViewer.Position != 29)
            throw new Exception($"Program playback failed {status.Text}, frame {sequenceViewer.Position}");
        long lastFrame = sequenceViewer.Position;
        FileAction(Operation.Import, wave);
        var audio = document.Sources.Single(item => item.Path == wave);
        if (!audio.HasAudio || audio.Width != 0 || sourceViewer.Id != audio.Id)
            throw new Exception("Audio-only import failed");
        sourceViewer.ClickPlay();
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        if (transport.Queued != 0 || transport.Active != null || sourceViewer.Position != 29)
            throw new Exception($"Audio-only playback failed {status.Text}");
        await Task.Delay(350);
        sourceViewer.ClickPlay();
        for (int i = 0; i < 150 && sourceViewer.Position < 5; i++) await Task.Delay(20);
        if (transport.Queued <= 0 || sourceViewer.Position < 5) throw new Exception("WAV restart failed");
        sequenceViewer.Seek(0);
        sequenceViewer.ClickPlay();
        await transport.Completion.WaitAsync(TimeSpan.FromSeconds(6));
        if (sequenceViewer.Position != 29) throw new Exception("WAV to sequence switch failed");
        AppendMedia(audio);
        if (sequenceViewer.Position != 30 || FrameTime.Count(document.Length(selected!.Value.Id), selected.Value.FrameRate) != 60)
            throw new Exception("Audio-only append failed");
        await sequenceViewer.Pending;
        Console.WriteLine($"PLAYBACK_OK paused={paused} last={lastFrame}");
    }

    internal async Task VerifyLibrary()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        string path = Path.Combine(Path.GetTempPath(), "项目库.db");
        byte[] before = File.ReadAllBytes(path);
        await LoadLibrary(path);
        if (projects.Children.Count != 2 || projects.Children[1] is not Button button ||
            button.Content is not string label || !label.StartsWith("项目 🎬", StringComparison.Ordinal))
            throw new Exception("Library entry missing");
        button.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));
        await (opening ?? throw new Exception("Project button did not start loading"));
        if (document == null || library != null || !before.AsSpan().SequenceEqual(File.ReadAllBytes(path)))
            throw new Exception("Library selection failed");
        Create();
        if (document.Sequences.Count != 1) throw new Exception("Library copy is not editable");
    }

    internal void VerifyRecovery()
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        if (Title != "Oak   /   工程" || menu.Items[0] is not MenuItem { Header: "文件" })
            throw new Exception("Chinese menu");
        Begin(RecoveryJournal.Recover(recovery, RecoveryJournal.Find(recovery).Single()));
        if (!document.Sequences.Any(seq => seq.Name == "关窗前") || EditHistory.CanUndo)
            throw new Exception("Last edit not restored or history leaked");
    }
}
