using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private static void SendKey(Control target, Key key, KeyModifiers modifiers = KeyModifiers.Control)
    {
        target.RaiseEvent(new KeyEventArgs { RoutedEvent = KeyDownEvent, Key = key, KeyModifiers = modifiers });
    }

    internal async Task Verify(string media)
    {
        Console.WriteLine($"UI_LANG={System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName}");
        if (Title != "Oak   /   Project" || menu.Items[0] is not MenuItem { Header: "File" })
            throw new Exception("English menu");
        var requested = new List<Operation>();
        chooseFile = op => { requested.Add(op); return Task.FromResult<string?>(null); };
        SendKey(this, Key.O);
        SendKey(this, Key.L);
        SendKey(this, Key.N, KeyModifiers.None);
        SendKey(this, Key.Q);
        if (document != null || picking || !requested.SequenceEqual([Operation.Open, Operation.Library]))
            throw new Exception("Cancelled picker or shortcut interception");
        SendKey(this, Key.N);
        SendKey(this, Key.I);
        SendKey(this, Key.S, KeyModifiers.Control | KeyModifiers.Shift);
        SendKey(this, Key.Z);
        SendKey(this, Key.Y);
        if (document == null || picking || !requested.SequenceEqual([Operation.Open, Operation.Library, Operation.Import, Operation.Save]))
            throw new Exception("Cancelled project picker");
        chooseFile = ChooseFile;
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
        chooseFile = _ => Task.FromResult<string?>(media);
        SendKey(apply, Key.I);
        chooseFile = ChooseFile;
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
            chooseFile = _ => Task.FromResult<string?>(path);
            SendKey(apply, Key.S, KeyModifiers.Control | KeyModifiers.Shift);
            chooseFile = ChooseFile;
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
        var cancelled = LoadLibrary(path);
        SendKey(this, Key.Escape, KeyModifiers.None);
        await cancelled;
        if (library != null || status.Text != Labels.Cancelled) throw new Exception("Library cancel");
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
