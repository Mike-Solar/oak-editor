using Avalonia.Controls;
using Avalonia.Interactivity;
using Avalonia.Input;
using System.Text.Json.Nodes;
namespace OakEffects;

public sealed partial class MainWindow
{
    async void ProjectAction(object? s, RoutedEventArgs e)
    {
        vm.Playing = false;
        try
        {
            var command = (s as Control)?.Tag?.ToString() ?? "Settings";
            switch (command)
            {
                case "Sample":
                    if (await CanDiscard())
                        vm.Open(System.Text.Encoding.UTF8.GetBytes(Demo.Project().ToJsonString()), "Solstice", false);
                    return;
                case "New project":
                    if (!await CanDiscard())
                        return;
                    break;
                case "Import":
                    if (await Pick("Import compositions", "*.oakfx", "*.aep", "*.json") is { } path)
                    {
                        var bytes = await File.ReadAllBytesAsync(path);
                        if (path.EndsWith(".oakfx", StringComparison.OrdinalIgnoreCase))
                            vm.ImportScenes(Editor.ReadProject(bytes));
                        else
                        {
                            using var source = new Editor();
                            source.Open(bytes, Path.GetFileNameWithoutExtension(path), path.EndsWith(".aep", StringComparison.OrdinalIgnoreCase));
                            vm.ImportScenes(Editor.ReadProject(System.Text.Encoding.UTF8.GetBytes(source.SerializeProject())));
                        }
                    }
                    return;
                case "Media":
                    await new AssetsDialog(vm).ShowDialog<bool>(this);
                    return;
                case "Remove":
                    vm.RemoveComposition();
                    return;
                case "Save as":
                    await SaveProject(true);
                    return;
                case "JSON":
                    await SaveFile("json", null);
                    return;
                case "Nest":
                    vm.Nest(NestChoice.SelectedIndex);
                    return;
            }
            await new ProjectDialog(vm, command).ShowDialog(this);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
    async void Save(object? sender, RoutedEventArgs e) => await SaveProject(false);
    async Task SaveProject(bool choose)
    {
        try
        {
            await SaveFile("oakfx", choose ? null : vm.ProjectPath);
        }
        catch (Exception ex) { vm.Status = ex.Message; }
    }
    bool saving;
    async Task SaveFile(string ext, string? destination)
    {
        if (saving)
            return;
        saving = true;
        try
        {
            var path = destination ?? await Destination(ext);
            if (path == null)
                return;
            if (!path.EndsWith("." + ext, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Wrong extension");
            var json = ext == "oakfx" ? vm.SerializeProject() : vm.Json;
            var version = vm.Version;
            var temp = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
            try
            {
                await File.WriteAllTextAsync(temp, json);
                File.Move(temp, path, true);
            }
            finally { File.Delete(temp); }
            if (vm.Version == version && ext == "oakfx")
                vm.SavedProject(path);
            vm.Status = L.Format("Saved {0}", path);
        }
        finally { saving = false; }
    }
    void LayerAction(object? s, RoutedEventArgs e) => Change(() =>
    {
        var command = (s as Control)?.Tag?.ToString();
        switch (command)
        {
            case "Up":
                vm.MoveLayer(1);
                return;
            case "Down":
                vm.MoveLayer(-1);
                return;
            case "Duplicate":
                vm.Duplicate();
                return;
            case "Mask":
                vm.AddMask();
                return;
        }
        object source = command switch
        {
            "solid" => new { solid = new { size = new[] { vm.Width, vm.Height }, rgba = new[] { 48, 43, 82, 255 } } },
            "ellipse" => new { ellipse = new { size = new[] { Math.Max(1, vm.Width / 3), Math.Max(1, vm.Height / 3) }, rgba = new[] { 250, 180, 110, 255 } } },
            _ => "null"
        };
        vm.Add(Demo.Object(new
        {
            id = vm.NextId,
            name = command,
            source
        }));
    });
}
