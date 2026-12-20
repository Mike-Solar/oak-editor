internal sealed partial class Workspace
{
    // Run after the grid has loaded a selected poster in the editor smoke test.
    private void VerifyBrowserReuse()
    {
        var surface = mediaScroll.Content;
        var poster = posters.Single().Image.Source;
        var button = mediaButtons.Values.Single();
        var menu = button.ContextMenu;
        var selectionBefore = mediaSelection.ToArray();
        ReloadBrowser(document.Sequences, document.Sources);
        if (!ReferenceEquals(surface, mediaScroll.Content) ||
            !ReferenceEquals(poster, posters.Single().Image.Source) ||
            !ReferenceEquals(button, mediaButtons.Values.Single()) ||
            !ReferenceEquals(menu, button.ContextMenu) ||
            !mediaSelection.SetEquals(selectionBefore))
            throw new Exception("Unchanged project bin lost its controls or poster");
    }
}
