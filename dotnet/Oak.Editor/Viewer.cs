using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Wayland;
using Avalonia.Threading;
using Oak.Application;
using Quercus;

internal sealed partial class Viewer : DockPanel
{
    private const int W = PreviewSurface.Width, H = PreviewSurface.Height;
    private readonly WaylandSubsurfaceControl plane;
    private readonly TextBlock output = new() { FontSize = 11, Foreground = Brushes.Silver,
        VerticalAlignment = VerticalAlignment.Center };
    internal string? PreviewSignal => output.Text;
    private readonly TextBlock counter = TimeLabel(Labels.CurrentTime, Brush.Parse("#E9B02A"));
    private readonly TextBlock duration = TimeLabel(Labels.Duration, Brushes.LightGray);
    private readonly Button first, previous, next, final, play;

    private static TextBlock TimeLabel(string name, IBrush brush)
    {
        var text = new TextBlock { FontFamily = new FontFamily("Noto Sans Mono"), FontSize = 12,
            Foreground = brush, VerticalAlignment = VerticalAlignment.Center };
        Avalonia.Automation.AutomationProperties.SetName(text, name);
        ToolTip.SetTip(text, name);
        return text;
    }
    private readonly PreviewTransport transport;
    private bool hasAudio, hasVideo;
    private readonly ScopeView scope = new();
    private readonly ComboBox views = new() { ItemsSource = Labels.Views, SelectedIndex = 0 };
    internal int ScopeSamples => scope.Samples;
    internal void SelectView(int mode) => views.SelectedIndex = mode;
    private long totalSamples;
    private readonly Action<string> report;
    private CancellationTokenSource? request;
    private sealed record Picture(long Tag, DisplayFrame Frame);
    private Picture? image;
    private long tag;
    private ProjectDocument? document;
    private Rational rate;
    private long position, last;
    private int width, height;
    public ulong? Id { get; private set; }
    public Task Pending { get; private set; } = Task.CompletedTask;
    private Picture? shown;
    private long presented;
    internal long PresentedTag => Volatile.Read(ref presented);
    internal long RequestedTag => tag;
    internal bool Presented => Displayed && Volatile.Read(ref presented) == tag;
    internal void RequestFeedback() => plane.RequestVideoFrame();
    internal event Action<long>? PositionChanged;
    internal long Position => position;
    public bool Displayed => image?.Tag == tag && ReferenceEquals(image, Volatile.Read(ref shown));

    public Viewer(PreviewTransport transport, string label, Action<string> report, bool scopes = false, Action<Point>? gridClick = null)
    {
        this.transport = transport;
        this.report = report;
        play = TransportButton("▶", Labels.Play, TogglePlay);
        play.Background = Brush.Parse("#3570AD");
        Avalonia.Automation.AutomationProperties.SetName(this, label);
        plane = new WaylandSubsurfaceControl((d, s) => new Presenter(this, d, s))
            { Width = W, Height = H, IsVisible = false };
        plane.Failed += error =>
        {
            Clear();
            report(error.Message);
        };
        first = TransportButton("|◀", Labels.First, () => Seek(0));
        previous = TransportButton("◀◀", Labels.Previous, () => Seek(position - 1));
        next = TransportButton("▶▶", Labels.Next, () => Seek(position + 1));
        final = TransportButton("▶|", Labels.Last, () => Seek(last));
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal, Spacing = 8,
            Children = { first, previous, play, next, final }
        };
        var controls = new Grid { ColumnDefinitions = new("*,Auto,*"), Height = 34, Margin = new Thickness(6, 0) };
        Grid.SetColumn(buttons, 1);
        controls.Children.Add(buttons);
        ToolTip.SetTip(output, Labels.PreviewSignal);
        var times = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { counter, output } };
        var left = new Viewbox { Child = times, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left };
        var right = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 6, Children = { duration } };
        var end = new Viewbox { Child = right, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Right };
        Grid.SetColumn(end, 2);
        controls.Children.Add(left);
        controls.Children.Add(end);
        if (scopes)
        {
            ToolTip.SetTip(views, Labels.Scopes);
            Avalonia.Automation.AutomationProperties.SetName(views, Labels.Scopes);
            views.SelectionChanged += (_, _) =>
            {
                if (views.SelectedIndex < 0) return;
                scope.IsVisible = views.SelectedIndex != 0;
                plane.IsVisible = false;
                scope.Reset();
                Request(position);
            };
            right.Children.Add(views);
        }
        SetDock(controls, Dock.Bottom);
        if (gridClick == null) Children.Add(controls);
        var screen = new Border
        {
            Background = Brushes.Black,
            Child = new Grid { Children = { new Viewbox { Stretch = Stretch.Uniform, Child = plane }, scope } }
        };
        if (gridClick != null)
        {
            screen.Cursor = new Avalonia.Input.Cursor(Avalonia.Input.StandardCursorType.Hand);
            screen.PointerPressed += (_, e) =>
            {
                if (!plane.IsVisible || !e.GetCurrentPoint(screen).Properties.IsLeftButtonPressed) return;
                gridClick(e.GetPosition(plane));
                e.Handled = true;
            };
        }
        if (scopes) AttachOverlayInput(screen);
        Children.Add(screen);
    }

    internal void ShowGrid(DisplayFrame grid)
    {
        Volatile.Write(ref image, new Picture(++tag, PreviewSurface.Center(grid)));
        plane.IsVisible = true;
        plane.RequestFrame();
    }

    private static Button TransportButton(string label, string hint, Action action)
    {
        var button = new Button
        {
            Content = label, Width = 26, Height = 23, Background = Brush.Parse("#333333"), MinHeight = 0, Padding = new Thickness(0),
            HorizontalContentAlignment = HorizontalAlignment.Center, VerticalContentAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("DejaVu Sans"), FontSize = 12, IsEnabled = false
        };
        Avalonia.Automation.AutomationProperties.SetName(button, hint);
        ToolTip.SetTip(button, hint);
        button.Click += (_, _) => action();
        return button;
    }

    public void Clear()
    {
        EndOverlay();
        transport.Stop(this);
        scope.Reset();
        play.IsEnabled = false;
        request?.Cancel();
        Volatile.Write(ref presented, 0);
        request = null;
        Id = null;
        document = null;
        first.IsEnabled = previous.IsEnabled = next.IsEnabled = final.IsEnabled = plane.IsVisible = false;
        duration.Text = counter.Text = "";
        Volatile.Write(ref image, null);
    }

    public void Load(ProjectDocument project, ulong id, int w, int h, Rational fps, Rational length, bool audio)
    {
        long initial = id == Id ? position : 0;
        Clear();
        hasAudio = audio;
        hasVideo = w > 0 && h > 0;
        if ((!hasVideo && !audio) || fps.Numerator <= 0 || fps.Denominator <= 0) return;
        totalSamples = FrameTime.Count(length, new(48000, 1));
        play.IsEnabled = totalSamples > 0;
        if (!hasVideo) w = h = 1;
        double scale = Math.Min((double)W / w, (double)H / h);
        width = Math.Clamp((int)Math.Round(w * scale), 1, W);
        height = Math.Clamp((int)Math.Round(h * scale), 1, H);
        rate = fps;
        document = project;
        Id = id;
        long frames = FrameTime.Count(length, rate);
        duration.Text = Timecode.Format(frames, rate);
        last = Math.Max(0, frames - 1);
        Seek(initial);
    }

    internal void Pause() => transport.Stop(this);

    public void Seek(long frame)
    {
        transport.Stop();
        Request(frame);
    }

    internal void Playing(bool active)
    {
        if (active) EndOverlay();
        play.Content = active ? "Ⅱ" : "▶";
        string hint = active ? Labels.Pause : Labels.Play;
        ToolTip.SetTip(play, hint);
        Avalonia.Automation.AutomationProperties.SetName(play, hint);
    }

    internal IEnumerable<(string Label, Button Control)> TransportCommands() =>
        [(Labels.Play + " / " + Labels.Pause, play), (Labels.First, first), (Labels.Previous, previous),
            (Labels.Next, next), (Labels.Last, final)];

    internal void ClickPlay() => play.RaiseEvent(new Avalonia.Interactivity.RoutedEventArgs(Button.ClickEvent));

    private void TogglePlay()
    {
        if (document == null || Id is not ulong id || !play.IsEnabled) return;
        if (transport.Active == this) { transport.Stop(); return; }
        if (position == last) Seek(0);
        transport.Start(this, document, id, position, rate, totalSamples, hasAudio, report);
    }

    internal void ResumeAt(long frame, long sample)
    {
        if (document == null || Id is not ulong id || !play.IsEnabled) return;
        if (position != frame) Seek(frame);
        transport.Start(this, document, id, position, rate, totalSamples, hasAudio, report, sample);
    }

    internal void Tick(long frame)
    {
        if (Math.Clamp(frame, 0, last) != position && Pending.IsCompleted) Request(frame);
    }

    private void Request(long frame)
    {
        if (document == null || Id is not ulong id) return;
        EndOverlay();
        request?.Cancel();
        tag++;
        position = Math.Clamp(frame, 0, last);
        PositionChanged?.Invoke(position);
        counter.Text = Timecode.Format(position, rate);
        first.IsEnabled = previous.IsEnabled = position > 0;
        final.IsEnabled = next.IsEnabled = position < last;
        if (!hasVideo) return;
        request = new();
        Pending = DrawAsync(document, id, request);
    }

    private async Task DrawAsync(ProjectDocument project, ulong id, CancellationTokenSource cancel)
    {
        try
        {
            // Finish the editor command and project queries before the worker takes the project lock.
            if (EditorSession.OpenFxEnabled) await Task.Yield();
            cancel.Token.ThrowIfCancellationRequested();
            var time = new Rational(checked(position * rate.Denominator), rate.Numerator);
            var frame = await project.RenderAsync(id, time, width, height, cancel.Token);
            cancel.Token.ThrowIfCancellationRequested();
            if (views.SelectedIndex > 0)
            {
                var data = await Task.Run(() => new VideoScopes(frame), cancel.Token);
                cancel.Token.ThrowIfCancellationRequested();
                scope.Show(data, views.SelectedIndex);
                return;
            }
            Volatile.Write(ref image, new Picture(tag, PreviewSurface.Center(frame)));
            plane.IsVisible = true;
            plane.RequestFrame();
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!cancel.IsCancellationRequested)
            {
                scope.Reset();
                Volatile.Write(ref image, null);
                transport.Stop(this);
                counter.Text = "—";
                plane.IsVisible = false;
                report(error is OperationCanceledException ? Labels.Cancelled : error.Message);
            }
        }
        finally
        {
            if (request == cancel) request = null;
            cancel.Dispose();
        }
    }

    private sealed partial class Presenter : IWaylandSubsurfaceRenderer
    {
        [LibraryImport("oakgpu")] private static partial nint gpu_open_preview(nint display, nint surface, int sdr);
        [LibraryImport("oakgpu")] private static partial int gpu_output_mode(nint handle);
        private int mode;
        [LibraryImport("oakgpu")] private static partial long gpu_presented(nint handle);
        [LibraryImport("oakgpu")] private static partial uint gpu_close(nint handle);
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview(nint handle, float* pixels, int w, int h, int pq, long tag);
        private readonly nint handle;
        private readonly Viewer owner;
        private readonly PresentationRetry retry;

        public Presenter(Viewer owner, nint display, nint surface)
        {
            this.owner = owner;
            retry = new(callback => Dispatcher.UIThread.Post(() =>
                DispatcherTimer.RunOnce(callback, TimeSpan.FromMilliseconds(40))), () =>
            {
                if (owner.plane.IsEffectivelyVisible) owner.RequestFeedback();
            });
            handle = gpu_open_preview(display, surface, App.SdrPreview ? 1 : 0);
            if (handle == 0) throw new InvalidOperationException("Vulkan preview unavailable");
        }

        public PixelSize GetBufferSize(PixelSize suggestedSize) => new(W, H);
        public bool CommitsSurface => true;
        public unsafe void Draw(PixelSize size)
        {
            var picture = Volatile.Read(ref owner.image);
            if (picture == null) return;
            var frame = picture.Frame;
            fixed (float* p = frame.Pixels.Span)
            {
                int result = gpu_preview(handle, p, W, H, frame.IsPq ? 1 : 0, picture.Tag);
                if (result == 1) return;
                if (result == 2) { retry.Defer(); return; }
                if (result != 0) throw new InvalidOperationException($"Vulkan submission failed ({result})");
            }
            int actual = gpu_output_mode(handle);
            if (mode != actual)
            {
                mode = actual;
                string signal = actual == 10 ? "HDR10" : "SDR";
                Console.WriteLine($"PREVIEW_SIGNAL={signal}");
                Dispatcher.UIThread.Post(() => owner.output.Text = signal);
            }
            Volatile.Write(ref owner.presented, gpu_presented(handle));
            Volatile.Write(ref owner.shown, picture);
        }
        public void Dispose()
        {
            retry.Dispose();
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presented, 0);
            Dispatcher.UIThread.Post(() => owner.output.Text = "");
            gpu_close(handle);
        }
    }
}
