using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Headless;
using Avalonia.Markup.Xaml;

namespace OakEffects;

public sealed partial class App : Application
{
    [STAThread]
    public static int Main(string[] args)
    {
        var builder = AppBuilder.Configure<App>().WithInterFont();
        if (args is ["--smoke" or "--check-aep" or "--check-project", var file, ..])
        {
            builder.UseSkia().UseHarfBuzz()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            using var editor = new Editor();
            var window = new MainWindow(editor);
            window.Show();
            if (args[0] == "--check-project")
                window.CheckProject(file);
            else if (args[0] == "--check-aep")
                window.CheckImports(args[1..]);
            else
                window.Smoke(file, args.ElementAtOrDefault(2));
            window.Close();
            return 0;
        }
        return builder.UsePlatformDetect().StartWithClassicDesktopLifetime(args);
    }

    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow();
        base.OnFrameworkInitializationCompleted();
    }
}
