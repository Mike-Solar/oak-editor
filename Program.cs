using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;

namespace OakEffects;

public sealed partial class App : Application
{
    // The Avalonia designer calls this convention-based entry point without Main.
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().WithInterFont();

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--nodes-check" or "--edit-check" or "--smoke" or "--check-aep" or "--check-project", var file, ..])
        {
            AppBuilder.Configure<App>().WithInterFont().UseSkia().UseHarfBuzz()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            using var editor = new Editor();
            var window = new MainWindow(editor);
            window.Show();
            if (args[0] == "--nodes-check")
                window.CheckNodes(file);
            else if (args[0] == "--edit-check")
                window.CheckEditing(file);
            else if (args[0] == "--check-project")
                window.CheckProject(file);
            else if (args[0] == "--check-aep")
                window.CheckImports(args[1..]);
            else
                window.Smoke(file, args.ElementAtOrDefault(2));
            window.Close();
            return 0;
        }
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        L.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
