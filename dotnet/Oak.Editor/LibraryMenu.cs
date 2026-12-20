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
            Item(Label("delete", "Delete"), Delete),
            Item(Local("打开并自动保存到此库", "Open with autosave to this library"), () =>
            {
                if (Current()) opening = OpenLive(snapshot, target, index);
            }),
            Item(Local("显示项目详情", "Show project details"), () =>
            {
                if (Current()) opening = ShowDetails(snapshot, index);
            }) } };
    }

    // Deriving stats can replay the project journal. Do this only for a
    // requested row, off the UI thread and while its snapshot is pinned.
    private async Task ShowDetails(LibrarySnapshot snapshot, int index)
    {
        picking = true;
        menu.IsEnabled = shellBody.IsEnabled = false;
        var previous = status.Text;
        status.Text = Local("正在读取项目详情…", "Reading project details…");
        try
        {
            var info = await Task.Run(() => snapshot.Details(index));
            var row = snapshot.Projects[index];
            var button = (Button)projects.Children[index + 1];
            string Column(string key, string fallback) => Labels.Translate("manager.col." + key, fallback);
            var modified = info.ModifiedSeconds is >= 0 and <= 253402300799
                ? DateTimeOffset.FromUnixTimeSeconds(info.ModifiedSeconds).ToLocalTime().ToString("g") : "—";
            long seconds = Math.Max(0, info.DurationMilliseconds) / 1000;
            string duration = $"{seconds / 3600:D2}:{seconds / 60 % 60:D2}:{seconds % 60:D2}";
            button.Content = $"{row.Name}    {row.Uuid}\n" +
                $"{Column("modified", "Modified")}  {modified}    {Column("duration", "Duration")}  {duration}\n" +
                $"{Column("tracks", "Tracks")}  {info.Tracks}    {Column("clips", "Clips")}  {info.Clips}    " +
                $"{Column("footage", "Footage")}  {info.Footage}";
            status.Text = previous;
        }
        catch (Exception error) { status.Text = error.Message; }
        finally { picking = false; menu.IsEnabled = shellBody.IsEnabled = true; }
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
