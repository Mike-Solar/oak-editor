using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Oak.Application;
using Quercus;

internal sealed partial class Workspace
{
    private readonly HashSet<ulong> angleSelection = [];
    private readonly Button createCameras = new() { Content = Labels.CreateCameras };
    private readonly CheckBox cutAngle = new() { Content = Labels.CutAngle };
    private readonly WrapPanel angleButtons = new();
    private readonly TextBlock cameraHint = new() { Text = Labels.CameraHint, TextWrapping = TextWrapping.Wrap };
    private Viewer? mosaic;
    private bool camerasVisible;
    private CameraGrid? cameraGrid;
    private Multicam? displayedCamera;
    private CancellationTokenSource? cameraRequest;
    private Task cameraWork = Task.CompletedTask;
    private bool refreshCameras;

    private Control BuildCameras()
    {
        ToolTip.SetTip(createCameras, Labels.CameraHint);
        createCameras.Click += (_, _) => Try(CreateCameras);
        mosaic = new Viewer(transport, Labels.Cameras, error => status.Text = error,
            gridClick: point => Try(() => SelectAngle(cameraGrid?.Hit(point.X, point.Y) ?? -1)));
        var footer = new StackPanel { Margin = new Thickness(5), Children = { cameraHint, angleButtons, cutAngle } };
        var scroll = new ScrollViewer { Content = footer, MaxHeight = 140 };
        DockPanel.SetDock(scroll, Dock.Bottom);
        return new DockPanel { Children = { scroll, mosaic } };
    }

    private CheckBox AngleSelector(Footage source)
    {
        var selector = new CheckBox { MinWidth = 22, Padding = new Thickness(0), IsChecked = angleSelection.Contains(source.Id) };
        ToolTip.SetTip(selector, Labels.Angle + " · " + Path.GetFileName(source.Path));
        Avalonia.Automation.AutomationProperties.SetName(selector, Labels.Angle);
        selector.IsCheckedChanged += (_, _) =>
        {
            if (selector.IsChecked == true) angleSelection.Add(source.Id);
            else angleSelection.Remove(source.Id);
            UpdateCameraButton();
        };
        return selector;
    }

    private void UpdateCameraButton() => createCameras.IsEnabled =
        selected is { } seq && angleSelection.Count >= 2 && document.Length(seq.Id).Numerator == 0;

    private void CreateCameras()
    {
        if (selected is not { } seq || !createCameras.IsEnabled) return;
        var ids = document.Sources.Where(f => angleSelection.Contains(f.Id)).Select(f => f.Id).ToArray();
        Change(() => document.CreateMulticam(seq.Id, ids, $"{seq.Name} · {Labels.Cameras}"));
        sequenceViewer.Seek(0);
        left.Select(2);
    }

    private static Rational SequenceTime(Sequence sequence, long frame) =>
        new(checked(frame * sequence.FrameRate.Denominator), sequence.FrameRate.Numerator);

    private void SelectAngle(int index, bool shortcut = false)
    {
        if (!camerasVisible || selected is not { } seq) return;
        // Rendering may lag audio. Take both values before Change stops playback.
        bool resume = transport.Active == sequenceViewer;
        long frame = resume ? transport.ClockFrame : sequenceViewer.Position;
        long sample = transport.ClockSample;
        var range = transport.PlaybackRange;
        var time = SequenceTime(seq, frame);
        var state = document.CameraAt(seq.Id, time);
        if (state == null || (uint)index >= state.Angles.Count || state.Current == index) return;
        if (!shortcut && state.Node != displayedCamera?.Node) return;
        Change(() => document.SwitchAngle(seq.Id, time, index, cutAngle.IsChecked == true));
        if (resume) sequenceViewer.ResumeAt(frame, sample, range);
    }

    private void ResetCameras()
    {
        refreshCameras = false;
        cameraRequest?.Cancel();
        cameraRequest = null;
        displayedCamera = null;
        cameraGrid = null;
        angleButtons.Children.Clear();
        cameraHint.IsVisible = true;
        mosaic?.Clear();
    }

    private void ScheduleCameras()
    {
        if (!camerasVisible || selected == null) return;
        if (cameraRequest != null)
        {
            refreshCameras = true;
            return;
        }
        cameraRequest = new();
        cameraWork = UpdateCameras(cameraRequest);
    }

    private async Task UpdateCameras(CancellationTokenSource request)
    {
        var token = request.Token;
        try
        {
            do
            {
                refreshCameras = false;
                if (selected is not { } seq) return;
                var time = SequenceTime(seq, sequenceViewer.Position);
                var state = document.CameraAt(seq.Id, time);
                if (state == null) { ResetCameras(); return; }
                var grid = new CameraGrid(state.Rows, state.Columns, state.Angles.Count, seq.Width, seq.Height);
                var frames = new List<DisplayFrame>();
                foreach (var angle in state.Angles)
                {
                    frames.Add(await document.RenderAngleAsync(state, angle, time, grid, token));
                    token.ThrowIfCancellationRequested();
                }
                // A single surface needs one transfer. Only a mixed wall needs
                // another pass for its SDR angles, including empty angles.
                if (frames.Any(f => f.IsPq))
                    for (int i = 0; i < frames.Count; i++)
                        if (!frames[i].IsPq)
                            frames[i] = await document.RenderAngleAsync(state, state.Angles[i], time, grid, token, forcePq: true);
                token.ThrowIfCancellationRequested();
                if (refreshCameras && transport.Active != sequenceViewer) continue;
                mosaic!.ShowGrid(grid.Compose(frames, state.Current));
                cameraHint.IsVisible = false;
                cameraGrid = grid;
                if (displayedCamera?.Node != state.Node || displayedCamera.Current != state.Current)
                {
                    angleButtons.Children.Clear();
                    for (int i = 0; i < state.Angles.Count; i++)
                    {
                        int index = i;
                        var button = ActionButton($"{i + 1} · {state.Angles[i].Name}", () => SelectAngle(index));
                        ToolTip.SetTip(button, $"{i + 1} · {state.Angles[i].Name}");
                        if (i == state.Current) button.Background = Panels.Accent;
                        angleButtons.Children.Add(button);
                    }
                }
                displayedCamera = state;
            } while (refreshCameras);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception error)
        {
            if (!token.IsCancellationRequested)
            {
                ResetCameras();
                status.Text = error.Message;
            }
        }
        finally
        {
            if (cameraRequest == request) cameraRequest = null;
            request.Dispose();
        }
    }
}
