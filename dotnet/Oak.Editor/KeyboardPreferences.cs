using Avalonia;
using Avalonia.Controls;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Platform.Storage;
using Oak.Application;

internal sealed partial class Workspace
{
    // Work on a private copy until Apply. The original file may also contain
    // commands from a newer or older Rust version that we cannot execute.
    private (TabItem Tab, Action Apply) KeyboardPreferences()
    {
        string T(string key, string fallback) => Labels.Translate("preferences.keyboard." + key, fallback);
        var draft = ShortcutFile.Parse(shortcutFile.ToString());
        var search = new TextBox { PlaceholderText = T("search", Local("搜索命令", "Search commands")), Tag = "key-search" };
        var list = new ListBox { Height = 200, Tag = "key-list" };
        var note = new TextBlock { TextWrapping = Avalonia.Media.TextWrapping.Wrap };
        var capture = new Button { Tag = "key-record", MinWidth = 130 };
        var clear = new Button { Tag = "key-clear", Content = T("unbound", Local("解绑", "Unbind")) };
        var reset = new Button { Tag = "key-reset", Content = T("reset_selected", Local("恢复默认", "Reset")) };
        var all = new Button { Tag = "key-defaults", Content = T("reset_all", Local("全部重置", "Reset all")) };
        var import = new Button { Content = T("import", "Import…") };
        var export = new Button { Content = T("export", "Export…") };
        bool recording = false;

        string[] Keys(Shortcuts.Entry entry) => draft[entry.Id] is string value ? [value] : entry.Keys;
        void ShowKey()
        {
            recording = false;
            var action = list.SelectedItem as Shortcuts.Entry;
            capture.IsEnabled = clear.IsEnabled = reset.IsEnabled = action != null;
            capture.Content = action == null ? "—" : Keys(action).Length == 0 ? T("unbound", "None") : string.Join(" / ", Keys(action).Select(k =>
                Shortcuts.Parse(k)?.ToString() ?? T("unbound", "None")));
        }
        void Filter()
        {
            string term = search.Text?.Trim() ?? "";
            bool Matches(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
            list.ItemsSource = Shortcuts.Registry.Where(a => Matches(a.Id) || Matches(a.ToString()) ||
                Keys(a).Any(k => Matches(k) || Matches(Shortcuts.Parse(k)?.ToString() ?? ""))).ToArray();
            list.SelectedIndex = list.ItemCount > 0 ? 0 : -1;
            ShowKey();
        }
        void ChangeKey(string? value)
        {
            if (list.SelectedItem is not Shortcuts.Entry action) return;
            note.Text = "";
            var desired = (value == null ? action.Keys : [value]).Select(Shortcuts.Parse).OfType<KeyGesture>().ToArray();
            if (desired.Any(g => Shortcuts.Reserved(action.Id, g)))
            {
                note.Text = Labels.Library;
                ShowKey();
                return;
            }
            foreach (var other in Shortcuts.Registry)
            {
                if (other == action || !Keys(other).Any(k => Shortcuts.Parse(k) is { } parsed && desired.Contains(parsed))) continue;
                draft.Set(other.Id, "");
                note.Text = T("conflict", "Binding moved from {action}").Replace("{action}", other.ToString());
            }
            draft.Set(action.Id, value);
            ShowKey();
        }
        search.TextChanged += (_, _) => Filter();
        list.SelectionChanged += (_, _) => ShowKey();
        capture.Click += (_, _) =>
        {
            capture.Focus();
            recording = true;
            capture.Content = T("capturing", "Press keys…");
        };
        capture.LostFocus += (_, _) => ShowKey();
        capture.AddHandler(KeyDownEvent, (_, e) =>
        {
            if (!recording) return;
            e.Handled = true;
            if (e.Key == Key.Escape) ShowKey();
            else if (Shortcuts.Format(e.Key, e.KeyModifiers) is string value) ChangeKey(value);
        }, RoutingStrategies.Tunnel);
        clear.Click += (_, _) => ChangeKey("");
        reset.Click += (_, _) => ChangeKey(null);
        all.Click += (_, _) =>
        {
            foreach (var action in Shortcuts.Registry) draft.Set(action.Id, null);
            note.Text = T("reset_all_done", "Defaults restored");
            Filter();
        };
        import.Click += async (_, _) =>
        {
            try
            {
                var provider = TopLevel.GetTopLevel(import)!.StorageProvider;
                using var file = (await provider.OpenFilePickerAsync(new() { AllowMultiple = false })).FirstOrDefault();
                if (file?.TryGetLocalPath() is not string path) return;
                draft = Shortcuts.Load(path);
                Filter();
                note.Text = T("imported", "Imported");
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        export.Click += async (_, _) =>
        {
            try
            {
                using var file = await TopLevel.GetTopLevel(export)!.StorageProvider
                    .SaveFilePickerAsync(new() { SuggestedFileName = "shortcuts", ShowOverwritePrompt = true });
                if (file?.TryGetLocalPath() is not string path) return;
                draft.Save(path, false);
                note.Text = T("exported", "Exported");
            }
            catch (Exception ex) { note.Text = ex.Message; }
        };
        Filter();
        var tab = new TabItem { Header = Labels.Translate("preferences.section.keyboard", Local("键盘", "Keyboard")),
            Content = new StackPanel { Spacing = 7, Margin = new Thickness(12),
                Children = { search, list, Row(capture, clear, reset), Row(import, export, all), note } } };
        return (tab, () =>
        {
            if (draft.ToString() == shortcutFile.ToString()) return;
            _ = Shortcuts.Build(draft);
            if (!App.Smoke) draft.Save(ShortcutPath, true);
            SetShortcuts(draft);
        });
    }
}
