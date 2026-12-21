using Avalonia;
using Avalonia.Controls;
using Quercus;

internal sealed partial class Workspace
{
    private void NewBinFolder()
    {
        var parent = (bins.SelectedItem as Folder)?.Id;
        AskValue(Local("新建文件夹", "New folder"), "", name => Change(() => document.NewFolder(name.Trim(), parent)));
    }

    // A folder is a project bin, never a directory on the media volume.
    private void DrawFolders(ulong? parent, string query)
    {
        foreach (var item in entries.Where(e => e.Folder != null && e.Parent == parent &&
            e.Folder.Contains(query, StringComparison.OrdinalIgnoreCase)))
        {
            var button = MediaEntry(item.Folder!, "▸", Local("文件夹", "Folder"), () =>
                bins.SelectedItem = bins.Items.OfType<Folder>().First(f => f.Id == item.Id));
            button.ContextMenu = new ContextMenu { Items = {
                MoveEntryMenu(() => [item.Id]),
                Item(Local("从项目中移除", "Remove from project"), () => RequestRemoveEntries([item.Id]))
            } };
            rows.Children.Add(button);
        }
    }

    private MenuItem MoveEntryMenu(Func<ulong[]> targets)
    {
        var menu = new MenuItem { Header = Local("移动到文件夹", "Move to folder") };
        menu.SubmenuOpened += (_, _) =>
        {
            menu.Items.Clear();
            var ids = targets();
            var excluded = ids.ToHashSet();
            foreach (var entry in entries)
                if (entry.Parent is ulong parent && excluded.Contains(parent)) excluded.Add(entry.Id);
            foreach (var folder in bins.Items.OfType<Folder>())
            {
                if (folder.Id is ulong id && excluded.Contains(id)) continue;
                var move = Item(folder.Id == null ? Local("项目根目录", "Project root") : folder.Name,
                    () => Change(() => document.EditBin(ids, folder.Id)));
                move.IsEnabled = entries.Any(e => ids.Contains(e.Id) && e.Parent != folder.Id);
                menu.Items.Add(move);
            }
        };
        menu.Items.Add(new MenuItem { IsEnabled = false });
        return menu;
    }

    private void RequestRemoveEntries(ulong[] ids)
    {
        if (ids.Length == 0) return;
        var title = Local("从项目中移除", "Remove from project");
        var yes = new Button { Content = title };
        var no = new Button { Content = Local("取消", "Cancel"), IsCancel = true };
        var message = new TextBlock { Text = Local($"从项目中移除 {ids.Length} 项？磁盘文件将保留。",
            $"Remove {ids.Length} item(s) from the project? Files on disk will be kept.") };
        var dialog = new Window { Title = title, SizeToContent = SizeToContent.WidthAndHeight,
            WindowStartupLocation = WindowStartupLocation.CenterOwner, Content = new StackPanel
            { Margin = new Thickness(16), Spacing = 14, Children = { message, Row(no, yes) } } };
        yes.Click += (_, _) => Try(() =>
        {
            try
            {
                Change(() => document.EditBin(ids, null, remove: true));
                dialog.Close();
            }
            catch (EditException ex)
            {
                message.Text = ex.Message.Contains("not empty") ? Local("请先移出文件夹中的项目。", "Move the contents out first.") :
                    ex.Message.Contains("in use") ? Local("仍有时间线引用所选项目。", "A timeline still uses the selection.") : ex.Message;
            }
        });
        no.Click += (_, _) => dialog.Close();
        _ = dialog.ShowDialog(this);
    }
}
