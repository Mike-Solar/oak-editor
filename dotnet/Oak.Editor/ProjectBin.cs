using Avalonia.Controls.Primitives;
using Avalonia.Media;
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
            void OpenFolder() =>
                bins.SelectedItem = bins.Items.OfType<Folder>().First(f => f.Id == item.Id);
            var symbol = FolderSymbol();
            var button = MediaEntry(item.Folder!, symbol, Local("文件夹", "Folder"), () =>
            {
                mediaSelection.Clear();
                chosenSequence = null;
                chosenFolder = item.Id;
                RefreshSelection();
            });
            WireMediaActivation(button, OpenFolder);
            button.ContextMenu = new ContextMenu { Items = {
                MoveEntryMenu(() => [item.Id]),
                Item(Local("从项目中移除", "Remove from project"), () => RequestRemoveEntries([item.Id]))
            } };
            folderButtons[item.Id] = button;
            folderSymbols[item.Id] = symbol;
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
        var plan = document.BinRemoval(ids);
        var title = Local("从项目中移除", "Remove from project");
        var body = new StackPanel { Margin = new Thickness(16), Spacing = 12 };
        var dialog = new Window
        {
            Title = title,
            Width = 460,
            MaxHeight = 520,
            SizeToContent = SizeToContent.Height,
            WindowStartupLocation = WindowStartupLocation.CenterOwner,
            Content = body
        };

        static TextBlock Paragraph(string text) => new() { Text = text, TextWrapping = TextWrapping.Wrap };

        static ScrollViewer NameList(string[] names) => new()
        {
            MaxHeight = 110,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            Content = new TextBlock
            {
                Text = string.Join("\n", names.Select(name => "• " + name)),
                TextWrapping = TextWrapping.Wrap
            }
        };

        void AddNames(string label, string[] names)
        {
            if (names.Length == 0) return;
            body.Children.Add(new TextBlock { Text = label, TextWrapping = TextWrapping.Wrap });
            body.Children.Add(NameList(names));
        }

        void ShowCloseOnly(string message)
        {
            body.Children.Clear();
            if (message.Length > 0) body.Children.Add(Paragraph(message));
            var close = new Button { Content = Local("关闭", "Close"), IsDefault = true, IsCancel = true };
            close.Click += (_, _) => dialog.Close();
            body.Children.Add(Row(close));
            close.Focus();
        }

        if (plan.Locked || plan.NonEmptyFolder)
        {
            var reasons = new List<string>();
            if (plan.Locked)
                reasons.Add(Local("请先解锁引用所选素材的轨道，再移除素材。",
                    "Unlock the tracks using these items before removing them."));
            if (plan.NonEmptyFolder)
                reasons.Add(Local("所选文件夹不为空，无法移除。请先移出文件夹中的项目。",
                    "The selected folder is not empty and cannot be removed. Move its contents out first."));
            body.Children.Add(Paragraph(string.Join("\n\n", reasons)));
            AddNames(Local("受影响的序列：", "Affected sequences:"), plan.SequenceNames);
            AddNames(Local("所选项目：", "Selected items:"), plan.ItemNames);
            var close = new Button { Content = Local("关闭", "Close"), IsDefault = true, IsCancel = true };
            close.Click += (_, _) => dialog.Close();
            body.Children.Add(Row(close));
            _ = dialog.ShowDialog(this);
            close.Focus();
            return;
        }

        body.Children.Clear();
        int count = plan.ItemNames.Length > 0 ? plan.ItemNames.Length : ids.Length;
        string confirmLabel;
        if (plan.ClipCount > 0)
        {
            string clips = plan.ClipCount == 1
                ? Local("1 个时间线片段", "1 timeline clip")
                : Local($"{plan.ClipCount} 个时间线片段", $"{plan.ClipCount} timeline clips");
            body.Children.Add(Paragraph(Local(
                $"移除所选项目将同时移除 {clips}，并在时间线上留下空隙。磁盘文件将保留。",
                $"Removing the selection from the project will also remove {clips}, leaving gaps on the timeline. Files on disk will be kept.")));
            AddNames(Local("受影响的序列：", "Affected sequences:"), plan.SequenceNames);
            confirmLabel = Local("同时移除片段", "Remove with clips");
        }
        else
        {
            body.Children.Add(Paragraph(Local(
                $"从项目中移除 {count} 项？磁盘文件将保留。",
                $"Remove {count} item(s) from the project? Files on disk will be kept.")));
            confirmLabel = title;
        }
        AddNames(Local("所选项目：", "Selected items:"), plan.ItemNames);

        var cancel = new Button { Content = Local("取消", "Cancel"), IsCancel = true, IsDefault = true };
        var confirm = new Button { Content = confirmLabel };
        cancel.Click += (_, _) => dialog.Close();
        confirm.Click += (_, _) =>
        {
            try
            {
                Change(() => document.RemoveFromBin(ids, plan));
                dialog.Close();
            }
            catch (Exception ex)
            {
                var message = ex.Message;
                if (message.Contains("locked", StringComparison.OrdinalIgnoreCase))
                    message = Local("请先解锁引用所选素材的轨道，再移除素材。",
                        "Unlock the tracks using these items before removing them.");
                else if (message.Contains("not empty", StringComparison.OrdinalIgnoreCase))
                    message = Local("所选文件夹不为空，无法移除。请先移出文件夹中的项目。",
                        "The selected folder is not empty and cannot be removed. Move its contents out first.");
                else if (message.Contains("in use", StringComparison.OrdinalIgnoreCase) ||
                    message.Contains("timeline", StringComparison.OrdinalIgnoreCase))
                    message = Local("仍有时间线引用所选项目，无法移除。",
                        "A timeline still uses the selection, so it cannot be removed.");
                if (message == "Project selection changed") message = Local("项目已更改，请重新选择要移除的项目。", "The project changed. Select the items again.");
                ShowCloseOnly(message);
            }
        };
        body.Children.Add(Row(cancel, confirm));
        _ = dialog.ShowDialog(this);
        cancel.Focus();
    }
}
