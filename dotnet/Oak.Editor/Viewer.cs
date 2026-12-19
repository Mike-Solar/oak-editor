using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Wayland;
using Oak.Application;
using Quercus;

internal sealed partial class Viewer : DockPanel
{
    private const int W = 640, H = 360;
    private readonly WaylandSubsurfaceControl plane;
    private readonly TextBlock counter = new();
    private readonly Button previous, next, play;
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
        play = new Button { Content = Labels.Play, IsEnabled = false };
        play.Background = Panels.Accent;
        play.Click += (_, _) => TogglePlay();
        Avalonia.Automation.AutomationProperties.SetName(this, label);
        plane = new WaylandSubsurfaceControl((d, s) => new Presenter(this, d, s))
            { Width = W, Height = H, IsVisible = false };
        plane.Failed += error =>
        {
            Clear();
            report(error.Message);
        };
        previous = Step("◀", -1, Labels.Previous);
        next = Step("▶", 1, Labels.Next);
        var controls = new WrapPanel
        {
            HorizontalAlignment = HorizontalAlignment.Center,
            Children = { previous, play, next, counter }
        };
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
            controls.Children.Add(views);
        }
        counter.Foreground = Brush.Parse("#E9B02A");
        counter.VerticalAlignment = VerticalAlignment.Center;
        counter.Margin = new Thickness(8, 0);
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
        Children.Add(screen);
    }

    internal void ShowGrid(DisplayFrame grid)
    {
        Volatile.Write(ref image, new Picture(++tag, grid));
        plane.IsVisible = true;
        plane.RequestFrame();
    }

    private Button Step(string label, int direction, string hint)
    {
        var button = new Button { Content = label, IsEnabled = false };
        Avalonia.Automation.AutomationProperties.SetName(button, hint);
        ToolTip.SetTip(button, hint);
        button.Click += (_, _) => Seek(position + direction);
        return button;
    }

    public void Clear()
    {
        transport.Stop(this);
        scope.Reset();
        play.IsEnabled = false;
        request?.Cancel();
        Volatile.Write(ref presented, 0);
        request = null;
        Id = null;
        document = null;
        previous.IsEnabled = next.IsEnabled = plane.IsVisible = false;
        counter.Text = "";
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
        last = Math.Max(0, FrameTime.Count(length, rate) - 1);
        Seek(initial);
    }

    internal void Pause() => transport.Stop(this);

    public void Seek(long frame)
    {
        transport.Stop();
        Request(frame);
    }

    internal void Playing(bool active) => play.Content = active ? Labels.Pause : Labels.Play;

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
        request?.Cancel();
        tag++;
        position = Math.Clamp(frame, 0, last);
        PositionChanged?.Invoke(position);
        counter.Text = $"{position} / {last}";
        previous.IsEnabled = position > 0;
        next.IsEnabled = position < last;
        if (!hasVideo) return;
        request = new();
        Pending = DrawAsync(document, id, request);
    }

    private async Task DrawAsync(ProjectDocument project, ulong id, CancellationTokenSource cancel)
    {
        try
        {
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
            var padded = new float[W * H * 4];
            for (int y = 0; y < height; y++)
                frame.Pixels.Span.Slice(y * width * 4, width * 4).CopyTo(
                    padded.AsSpan(((y + (H - height) / 2) * W + (W - width) / 2) * 4));
            Volatile.Write(ref image, new Picture(tag, new(W, H, frame.IsPq, padded)));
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
                report(error.Message);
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
        [LibraryImport("oakgpu")] private static partial nint gpu_open(nint display, nint surface);
        [LibraryImport("oakgpu")] private static partial long gpu_presented(nint handle);
        [LibraryImport("oakgpu")] private static partial uint gpu_close(nint handle);
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview(nint handle, float* pixels, int w, int h, int pq, long tag);
        private readonly nint handle;
        private readonly Viewer owner;
        public Presenter(Viewer owner, nint display, nint surface)
        {
            this.owner = owner;
            handle = gpu_open(display, surface);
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
                if (result != 0) throw new InvalidOperationException($"Vulkan submission failed ({result})");
            }
            Volatile.Write(ref owner.presented, gpu_presented(handle));
            Volatile.Write(ref owner.shown, picture);
        }
        public void Dispose()
        {
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presented, 0);
            gpu_close(handle);
        }
    }
}
