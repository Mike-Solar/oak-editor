

using Avalonia.Threading;
using System.Diagnostics;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void CheckProject(string audioPath)
    {
        vm.SetComposition("Test", 320, 180, 3, 24, "New project");
        vm.Add(Demo.Object(new
        {
            id = 1,
            name = "Sound",
            source = new
            {
                audio = new
                {
                    name = "track"
                }
            },
            audio = new
            {
                gain_db = -6,
                pan = 0,
                mute = false
            }
        }));
        vm.Bind("track", audioPath);
        vm.SetComposition("Nested", 320, 180, 2, 30, "New composition");
        vm.Nest(0);
        vm.Duplicate();
        vm.MoveLayer(-1);
        vm.Retime("In", 0.2, 0);
        if (vm.Rows[vm.Selection].Start != 0.2)
            throw new Exception("Trim failed");
        vm.History(true);
        vm.Quality = 2;
        vm.Frame = 17;
        string project = vm.SerializeProject();
        var folder = Directory.CreateTempSubdirectory("oak-project-");
        var filename = Path.Combine(folder.FullName, "sample.oakfx");
        ProjectFile data;
        try
        {
            var save = SaveFile("oakfx", filename);
            while (!save.IsCompleted)
            {
                Dispatcher.UIThread.RunJobs();
                Thread.Sleep(2);
            }
            save.GetAwaiter().GetResult();
            if (vm.HasChanges || Directory.GetFiles(folder.FullName).Length != 1)
                throw new Exception("Save state or temporary file leak");
            data = Editor.ReadProject(File.ReadAllBytes(filename));
        }
        finally { folder.Delete(true); }
        vm.Restore(data, null, false);
        if (vm.Assets().Single().Linked || vm.MultipleScenes == false || vm.Frame != 17 || vm.Quality != 2)
            throw new Exception("Offline project restore failed");
        vm.Restore(data, null, true);
        if (vm.SerializeProject() != project || !vm.HasAudio)
            throw new Exception("Project round trip failed");
        vm.SceneIndex = 0;
        vm.Add(Demo.Shape(vm.NextId, vm.Width, vm.Height));
        vm.X = "25";
        vm.Y = "10";
        vm.Apply();
        vm.AddMask();
        var inspector = new InspectorDialog(vm);
        inspector.Close();
        vm.History(true);
        vm.History(true);
        vm.History(true);
        if (vm.Fps != 24 || !vm.Assets().Single().Linked)
            throw new Exception("Audio reference lost");
        using (var player = Editor.Player(vm.Json, vm.Bindings))
        {
            float[] samples = new float[96000];
            player.Audio(0, samples);
            if (samples.All(x => x == 0))
                throw new Exception("Empty mix");
        }
        // Attenuate the test impulse before exercising the output device.
        vm.Edit(ls => ls[0]!["audio"]!["gain_db"] = -120);
        string? problem = null;
        using var audio = new AudioPreview(vm, err => problem = err);
        var timer = Stopwatch.StartNew();
        while (audio.Seconds < 0.12 && timer.ElapsedMilliseconds < 5000 && problem == null)
        {
            Dispatcher.UIThread.RunJobs();
            Thread.Sleep(5);
        }
        Console.WriteLine($"Audio consumed: {audio.Seconds:0.000} seconds");
        if (audio.Seconds < 0.12)
            throw new Exception(problem ?? "No device samples consumed");
        vm.ImportScenes(data);
        if (vm.Assets().Length != 2 || vm.Assets().Count(m => m.Linked) != 1)
            throw new Exception("Import collision");
        vm.RemoveComposition();
        if (vm.SceneNames.Length != 3)
            throw new Exception("Delete composition failed");
        vm.SavedProject("test.oakfx");
    }
}

public sealed partial class InspectorDialog
{
    internal void CheckEditing()
    {
        PropertyRow Find(string label) => rows.FirstOrDefault(r => r.Label.StartsWith(label, StringComparison.Ordinal)) ?? throw new Exception($"No {label} on {Heading.Text}");
        void Visit(string label)
        {
            Flush();
            Find(label).Run!();
        }
        void RootPage()
        {
            Flush();
            while (pages.Count > 1)
                pages.Pop();
            Refresh();
        }
        Find("Blend").Choice = "screen";
        Find("Start").Value = "0.25";
        Visit("Animation");
        Visit("scale_x");
        Visit("Key");
        Find("Value").Value = "1.2";
        Find("Interpolation").Choice = "bezier";
        Find("Out").Value = "0.2, 0.05";
        RootPage();
        Visit("Expressions");
        Visit("rotation");
        Find("Operation").Choice = "constant";
        Visit("Change operation");
        Find("constant").Value = "15";
        RootPage();
        Visit("Source ·");
        Visit("Shape");
        Visit("Stroke");
        Find("Dash lengths").Value = "6, 4";
        RootPage();
        Visit("Masks");
        Visit("Mask");
        Find("Feather").Value = "1";
        RootPage();
        Commit();
        if (vm.Selected!["blend"]!.ToString() != "screen" || vm.Selected["expressions"]!["rotation"]!["constant"]!.ToString() != "15")
            throw new Exception("Inspector failed to commit");
    }
}
