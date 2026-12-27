using Avalonia.Threading;
using Quercus;

namespace OakEffects;

public sealed partial class MainWindow
{
    internal void CheckLibrary()
    {
        var dir = Directory.CreateTempSubdirectory("oak-effects-db-");
        var file = Path.Combine(dir.FullName, "effects.db");
        try
        {
            var lib = library = new EffectsLibrary(file);
            T Wait<T>(Task<T> job)
            {
                while (!job.IsCompleted)
                {
                    Dispatcher.UIThread.RunJobs();
                    Thread.Sleep(3);
                }
                return job.GetAwaiter().GetResult();
            }
            vm.SetComposition("Library test", 640, 360, 3, 24, "New project");
            vm.Add(Demo.Title(1, 640, 360));
            var json = vm.SerializeProject();
            var first = Wait(lib.Save("A · 测试", json, null));
            var before = Wait(lib.Open(first.Head.Uuid));
            vm.Restore(EffectsLibrary.Decode(before), null, false);
            if (vm.SerializeProject() != json)
                throw new Exception("Database roundtrip failed");
            vm.Preset("rise");
            var next = vm.SerializeProject();
            var changed = Wait(lib.Save("A", next, first));
            bool rejected = false;
            try
            {
                Wait(lib.Save("A", json, before));
            }
            catch (IOException) { rejected = true; }
            catch (InvalidOperationException) { rejected = true; }
            var verified = Wait(lib.Open(first.Head.Uuid));
            vm.Restore(EffectsLibrary.Decode(verified), null, false);
            if (!rejected || vm.SerializeProject() != next || changed.Head != verified.Head)
                throw new Exception("Revision conflict check failed");
            Wait(lib.Save("B", json, null));
            if (Wait(lib.List()).Length != 2)
                throw new Exception("Missing library entry");
            async Task<bool> SaveCurrent()
            {
                await SaveProject(false);
                return vm.Checkout != null && !vm.HasChanges;
            }
            vm.SavedToLibrary(verified);
            vm.Frame = 6;
            var selected = vm.Selection;
            var nextAtFrame = vm.SerializeProject();
            foreach (var key in new[] { "media", "edit", "effects", "color", "deliver" })
            {
                SwitchPage(key);
                Dispatcher.UIThread.RunJobs();
                if (vm.Frame != 6 || vm.Selection != selected || vm.SerializeProject() != nextAtFrame)
                    throw new Exception("Workspace lost state: " + key);
            }
            SwitchPage("edit");
            TrimLayer(new Avalonia.Controls.Button { Tag = "In" }, new());
            if (Math.Abs(vm.Rows[selected].Start - 0.25) > 0.0001)
                throw new Exception("Trim failed");
            SwitchPage("color");
            Grade(new Avalonia.Controls.Button { Tag = "Gamma" }, new());
            if (!vm.Json.Contains("gamma", StringComparison.OrdinalIgnoreCase))
                throw new Exception("Grade failed");
            SwitchPage("media");
            if (!Wait(SaveCurrent()) || ProjectRows.SelectedIndex < 0 || entries.Length != 2)
                throw new Exception("Save failed: " + vm.Status);
            var stored = Wait(lib.Open(first.Head.Uuid));
            if (stored.Head != vm.Checkout!.Head || stored.Head == verified.Head)
                throw new Exception("Save revision mismatch");
            Console.WriteLine("Five workspaces, frame, selection, trim, grade and library save passed");
            Console.WriteLine("SQLite library, Unicode, reopen, revision conflict and independent copy passed");
        }
        finally { if (File.Exists(file)) EditorSession.CloseLibraryCopy(file); dir.Delete(true); }
    }
}
