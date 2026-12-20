using Quercus;

internal sealed partial class Workspace
{
    private ulong? selectedEffect;
    private bool effectOverlaySuppressed;
    private bool effectOverlayEventsWired;
    private bool effectOverlayWasPlaying;
    private long effectOverlayRedrawTag = -1;
    private (ulong Clip, ulong Node, long Revision, long Frame)? effectOverlayAttempt;

    private void ClearEffectSelection()
    {
        selectedEffect = null;
        effectOverlaySuppressed = false;
        effectOverlayWasPlaying = false;
        effectOverlayAttempt = null;
        effectOverlayRedrawTag = -1;
        sequenceViewer.EndOverlay();
        UpdateEffectSelection();
    }

    private void SelectEffect(ulong id, bool show = true)
    {
        if (graph is not { } view || !view.Effects.Contains(id)) return;
        if (!effectOverlayEventsWired)
        {
            sequenceViewer.OverlayIdle += SyncSelectedEffectOverlay;
            effectOverlayEventsWired = true;
        }
        bool changed = selectedEffect != id;
        selectedEffect = id;
        effectOverlaySuppressed = false;
        effectOverlayAttempt = null;
        effectOverlayRedrawTag = -1;
        if (changed || sequenceViewer.OverlayEffect != id) sequenceViewer.EndOverlay();
        UpdateEffectSelection();
        if (show) SyncSelectedEffectOverlay();
    }

    private void UpdateEffectSelection()
    {
        foreach (var (id, heading) in effectHeaders)
        {
            heading.Background = selectedEffect == id ? Panels.Accent : Panels.Header;
            heading.Foreground = selectedEffect == id ? Avalonia.Media.Brushes.White : Panels.Text;
        }
    }

    private bool EffectOverlayEligible(EffectGraph view, GraphNode node) =>
        selected?.Id == view.Sequence && inspectedClip == view.Clip && selectedEffect == node.Id &&
        view.Effects.Contains(node.Id) && node.Enabled && !view.Locked && EditorSession.OpenFxEnabled &&
        EditorSession.VideoEffects().Any(type => type.Id == node.Type && type.OpenFx);

    private void SuppressEffectOverlay(bool refresh)
    {
        effectOverlaySuppressed = true;
        effectOverlayAttempt = null;
        sequenceViewer.EndOverlay();
        if (refresh) Refresh();
    }

    private void ToggleEffectOverlay(EffectGraph view, GraphNode node)
    {
        if (sequenceViewer.OverlayEffect == node.Id)
        {
            SuppressEffectOverlay(refresh: true);
            return;
        }
        SelectEffect(node.Id, show: false);
        if (!EffectOverlayEligible(view, node) || selected is not { } sequence ||
            !sequenceViewer.Pending.IsCompleted) return;
        transport.Stop();
        ShowEffectOverlay(view, node, sequence, manual: true);
    }

    private void SyncSelectedEffectOverlay()
    {
        try
        {
            if (selectedEffect is not ulong id || effectOverlaySuppressed || eyedropper != null) return;
            if (transport.Active != null)
            {
                effectOverlayWasPlaying = true;
                sequenceViewer.EndOverlay();
                return;
            }
            if (effectOverlayWasPlaying)
            {
                effectOverlayWasPlaying = false;
                effectOverlayRedrawTag = -1;
            }
            if (graph is not { } view) return;
            var node = view.Nodes.SingleOrDefault(candidate => candidate.Id == id);
            if (node == null || !EffectOverlayEligible(view, node))
            {
                if (sequenceViewer.OverlayEffect == id) sequenceViewer.EndOverlay();
                return;
            }
            if (sequenceViewer.OverlayEffect != id && selected is { } sequence)
                ShowEffectOverlay(view, node, sequence, manual: false);
        }
        catch (Exception)
        {
        }
    }

    private void ShowEffectOverlay(EffectGraph view, GraphNode node, Sequence sequence, bool manual)
    {
        if (!EffectOverlayEligible(view, node) || transport.Active != null || !sequenceViewer.Pending.IsCompleted)
            return;
        if (!sequenceViewer.CanBeginOverlay(sequence))
        {
            RequestEffectOverlayFrame();
            return;
        }
        var attempt = (view.Clip, node.Id, view.Revision, sequenceViewer.RequestedTag);
        if (!manual && effectOverlayAttempt == attempt) return;
        effectOverlayAttempt = attempt;
        var overlay = document.OpenOverlay(view, node.Id);
        if (overlay == null)
        {
            if (manual) status.Text = Labels.NoOverlay;
            return;
        }
        if (manual) status.Text = Labels.OverlayHelp;
        sequenceViewer.BeginOverlay(overlay, sequence, () => SuppressEffectOverlay(manual), () => Try(() =>
        {
            RefreshGraph(keepOverlay: true);
            undoItem.IsEnabled = undo.IsEnabled = CanUndo;
            redoItem.IsEnabled = redo.IsEnabled = CanRedo;
            UpdateHistory();
        }), node.Id);
    }

    private void RequestEffectOverlayFrame()
    {
        if (transport.Active != null || !sequenceViewer.Pending.IsCompleted ||
            !sequenceViewer.OverlayFrameMissing || effectOverlayRedrawTag == sequenceViewer.RequestedTag) return;
        sequenceViewer.Redraw();
        effectOverlayRedrawTag = sequenceViewer.RequestedTag;
    }
}
