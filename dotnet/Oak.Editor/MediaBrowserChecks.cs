internal sealed partial class Workspace
{
    // Run after the grid has loaded a selected poster in the editor smoke test.
    private void VerifyBrowserReuse()
    {
        VerifyBrowserRemovalTargets();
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

    private static void VerifyBrowserRemovalTargets()
    {
        var selection = new HashSet<ulong> { 2, 4 };
        ulong[] order = [1, 2, 3, 4];
        void Expect(ulong[] actual, ulong[] expected, string scenario)
        {
            if (!actual.SequenceEqual(expected)) throw new Exception($"Browser removal targets: {scenario}");
        }
        Expect(BrowserMediaTargets(2, selection, order), [2, 4], "preserve selected member");
        Expect(BrowserMediaTargets(3, selection, order), [3], "replace selection for unselected member");
        if (!selection.SetEquals([2UL, 4UL])) throw new Exception("Browser removal changed selection");
    }
}
