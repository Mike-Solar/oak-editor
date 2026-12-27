using Avalonia.Controls;
using Avalonia.Interactivity;
using Quercus;

namespace OakEffects;

public sealed partial class MainWindow
{
    EffectsLibrary library = EffectsLibrary.Default;
    LibraryEntry[] entries = [];
    int refreshId;

    async void Workspace(object? sender, RoutedEventArgs e)
    {
        if (sender is Control { Tag: string key })
        {
            SwitchPage(key);
            if (key == "media")
                await ReloadProjects();
        }
    }

    void SwitchPage(string key)
    {
        foreach (var button in new[] { MediaTab, EditTab, EffectsTab, ColorTab, DeliverTab })
            button.IsChecked = Equals(button.Tag, key);
        MediaPane.IsVisible = key == "media";
        EditPane.IsVisible = key == "edit";
        DeliverPane.IsVisible = key == "deliver";
        InspectorPane.IsVisible = key is "effects" or "color";
        LayerTools.IsVisible = key == "effects";
        ColorTools.IsVisible = key == "color";
        InspectorScroll.Offset = default;
    }

    void Grade(object? sender, RoutedEventArgs e)
    {
        if (sender is Button { Tag: string name } && Array.IndexOf(vm.Effects, name) is int index && index >= 0)
        {
            vm.EffectIndex = index;
            AddEffect(sender, e);
        }
    }

    void TrimLayer(object? sender, RoutedEventArgs e) => Change(() =>
    {
        if (!vm.HasLayer)
            return;
        vm.Playing = false;
        var row = vm.Rows[vm.Selection];
        if (sender is Button { Tag: "In" })
            vm.Retime("In", vm.Frame / vm.Fps - row.Start, 0);
        else
            vm.Retime("Out", (vm.Frame + 1) / vm.Fps - row.End, 0);
    });

    async void RefreshLibrary(object? sender, RoutedEventArgs e) => await ReloadProjects();
    async Task ReloadProjects()
    {
        int request = ++refreshId;
        try
        {
            var items = await library.List();
            if (request != refreshId)
                return;
            entries = items;
            ProjectRows.ItemsSource = items.Select(x => $"{x.Name}   ·   {x.Uuid[..8]}").ToArray();
            ProjectRows.SelectedIndex = Array.FindIndex(items, x => x.Uuid == vm.Checkout?.Head.Uuid);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }

    async void OpenEntry(object? sender, RoutedEventArgs e)
    {
        int i = ProjectRows.SelectedIndex;
        if (saving || i < 0 || i >= entries.Length)
            return;
        string id = entries[i].Uuid;
        vm.Playing = false;
        try
        {
            if (!await CanDiscard())
                return;
            saving = true;
            IsEnabled = false;
            var stored = await library.Open(id);
            var data = EffectsLibrary.Decode(stored);
            IsEnabled = true;
            bool allow = data.Media.Count > 0 && await new AssetsDialog(data).ShowDialog<bool>(this);
            vm.Restore(data, null, allow);
            vm.SavedToLibrary(stored);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
        finally { saving = false; IsEnabled = true; }
    }
}
