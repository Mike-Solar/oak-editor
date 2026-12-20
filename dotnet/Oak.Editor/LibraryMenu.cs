using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Oak.Application;

internal sealed partial class Workspace
{
    // Bind commands to this snapshot and file identity, not to the same row
    // number in a library selected after a modal prompt has opened.
    private ContextMenu LibraryMenu(LibrarySnapshot snapshot, LibraryTarget target, int index)
    {
        var entry = snapshot.Projects[index];
        bool Current() => library == snapshot && targetLibrary == target && document == null && !picking;
        string Label(string key, string fallback) => Labels.Translate("manager." + key, fallback);
        void Rename()
        {
            if (!Current()) return;
            AskValue(Label("rename.title", "Rename project"), entry.Name, name =>
            {
                if (Current() && entry.Name != name)
                    opening = WriteLibrary(target.Path, "rename", entry.Uuid, name: name, expected: entry.Name);
            });
        }
        void Delete()
        {
            if (!Current()) return;
            var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true, IsDefault = true };
            var remove = new Button { Content = Label("delete", "Delete") };
            var prompt = new Window
            {
                Title = Label("delete.title", "Delete project"), Width = 460, MaxHeight = 480,
                SizeToContent = SizeToContent.Height, WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Content = new ScrollViewer { Content = new StackPanel { Margin = new Thickness(16), Spacing = 12,
                    Children = {
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Text = Label("delete.confirm",
                            "Delete “{name}” from the library? This cannot be undone.").Replace("{name}", entry.Name) },
                        new TextBlock { TextWrapping = TextWrapping.Wrap, Text = target.Path + "\n" + entry.Uuid },
                        Row(cancel, remove) } } }
            };
            cancel.Click += (_, _) => prompt.Close();
            remove.Click += (_, _) =>
            {
                prompt.Close();
                if (Current()) opening = WriteLibrary(target.Path, "delete", entry.Uuid, expected: entry.Name);
            };
            _ = prompt.ShowDialog(this);
            cancel.Focus();
        }
        return new ContextMenu { Items = {
            Item(Local("在此库中复制项目", "Duplicate in this library"), () =>
            {
                if (Current()) opening = WriteLibrary(target.Path, "duplicate", entry.Uuid);
            }),
            Item(Label("rename", "Rename…"), Rename),
            Item(Label("export", "Export…"), () =>
            {
                if (Current()) opening = ExportLibraryRow(snapshot, index);
            }),
            Item(Label("delete", "Delete"), Delete) } };
    }

    private async Task ExportLibraryRow(LibrarySnapshot snapshot, int index)
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        try
        {
            var path = await chooseFile(Operation.Save);
            if (path == null) return;
            await Task.Run(() => snapshot.ExportProject(index, path));
            status.Text = $"{Labels.Saved}   {path}";
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
    }
}
