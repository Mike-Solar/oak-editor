#if OAK_WAYLAND
using Avalonia.Wayland;
#endif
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

    internal static bool DisplayFailure;
    internal static bool NativeWayland
    {
        get; private set;
    }
#if OAK_WAYLAND
    [System.Runtime.InteropServices.LibraryImport("libdl.so.2", StringMarshalling = System.Runtime.InteropServices.StringMarshalling.Utf8)]
    private static partial nint dlopen(string name, int flags);

    static void KeepEglLoaded()
    {
        // NVIDIA EGL 620 can unload before the Wayland thread runs its TLS
        // destructors. Hold a process-lifetime reference only if already loaded.
        const int lazy = 1, noLoad = 4;
        try
        {
            _ = dlopen("libEGL_nvidia.so.0", lazy | noLoad);
        }
        catch (DllNotFoundException) { } // Linux without glibc
    }
#endif
    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--library-check" or "--motion-check" or "--nodes-check" or "--edit-check" or "--smoke" or "--check-aep" or "--check-project", var file, ..])
        {
            AppBuilder.Configure<App>().WithInterFont().UseSkia().UseHarfBuzz()
                .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false })
                .SetupWithoutStarting();
            using var editor = new Editor();
            var window = new MainWindow(editor);
            window.Show();
            if (args[0] == "--library-check")
                window.CheckLibrary();
            else if (args[0] == "--motion-check")
                window.CheckMotion(file);
            else if (args[0] == "--nodes-check")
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
#if OAK_WAYLAND
        if (Oak.Application.DisplayPolicy.Host == Oak.Application.DisplayHost.Wayland && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")))
        {
            var options = new WaylandPlatformOptions();
            NativeWayland = true;
            try
            {
                var code = AppBuilder.Configure<App>().With(options).UseWayland().UseSkia().UseHarfBuzz().WithInterFont().StartWithClassicDesktopLifetime(args);
                return DisplayFailure ? 1 : code;
            }
            finally { options.ShutdownWorker(); }
        }
#endif
        var result = BuildAvaloniaApp().StartWithClassicDesktopLifetime(args);
        return DisplayFailure ? 1 : result;
    }

    public override void Initialize()
    {
        AvaloniaXamlLoader.Load(this);
        L.Initialize(this);
    }

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var window = new MainWindow();
#if OAK_WAYLAND
            if (NativeWayland)
                window.Opened += (_, _) => KeepEglLoaded();
#endif
            desktop.MainWindow = window;
            if (desktop.Args is ["--display-check", ..])
                window.CheckDisplay(desktop.Args.ElementAtOrDefault(1));
        }
        base.OnFrameworkInitializationCompleted();
    }
}
