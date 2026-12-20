using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Threading;
using Avalonia.Wayland;
using Oak.Application;

internal sealed class WindowBackend
{
    public static bool SdrOnly => false;
    private readonly WaylandPlatformOptions options = new();
    public AppBuilder Configure(AppBuilder builder) => builder.With(options).UseWayland().UseSkia().UseHarfBuzz();
    internal static void CheckSdr() { }
    public void Stop() => options.ShutdownWorker();
}

internal sealed partial class Viewer
{
    private readonly WaylandSubsurfaceControl plane;
    private WaylandSubsurfaceControl CreatePlane() => new((d, s) => new Presenter(this, d, s));

    private sealed partial class Presenter : IWaylandSubsurfaceRenderer
    {
        [LibraryImport("oakgpu")] private static partial nint gpu_open_preview(nint display, nint surface, int sdr);
        [LibraryImport("oakgpu")] private static partial int gpu_output_mode(nint handle);
        private int mode;
        [LibraryImport("oakgpu")] private static partial long gpu_presented(nint handle);
        [LibraryImport("oakgpu")] private static partial uint gpu_close(nint handle);
        [LibraryImport("oakgpu")] private static unsafe partial int gpu_preview(nint handle, float* pixels, int w, int h, int pq, long tag);
        private readonly nint handle;
        private readonly Viewer owner;
        private readonly PresentationRetry retry;

        public Presenter(Viewer owner, nint display, nint surface)
        {
            this.owner = owner;
            retry = new(callback => Dispatcher.UIThread.Post(() =>
                DispatcherTimer.RunOnce(callback, TimeSpan.FromMilliseconds(40))), () =>
            {
                if (owner.plane.IsEffectivelyVisible) owner.RequestFeedback();
            });
            handle = gpu_open_preview(display, surface, App.SdrPreview ? 1 : 0);
            if (handle == 0) throw new InvalidOperationException("Vulkan preview unavailable");
        }

        private Picture? drawing;
        public PixelSize GetBufferSize(PixelSize suggestedSize)
        {
            // Keep viewport crop and upload dimensions from the exact same UI frame.
            drawing = Volatile.Read(ref owner.image);
            return drawing is { } p ? new(p.Frame.Width, p.Frame.Height) : new(W, H);
        }
        public bool CommitsSurface => true;
        public unsafe void Draw(PixelSize size)
        {
            var picture = drawing;
            drawing = null;
            if (picture == null) return;
            var frame = picture.Frame;
            fixed (float* p = frame.Pixels.Span)
            {
                int result = gpu_preview(handle, p, frame.Width, frame.Height, frame.IsPq ? 1 : 0, picture.Tag);
                if (result == 1) return;
                if (result == 2) { retry.Defer(); return; }
                if (result != 0) throw new InvalidOperationException($"Vulkan submission failed ({result})");
            }
            int actual = gpu_output_mode(handle);
            if (mode != actual)
            {
                mode = actual;
                string signal = actual == 10 ? "HDR10" : "SDR";
                Console.WriteLine($"PREVIEW_SIGNAL={signal}");
                Dispatcher.UIThread.Post(() => owner.output.Text = signal);
            }
            Volatile.Write(ref owner.presented, gpu_presented(handle));
            Volatile.Write(ref owner.shown, picture);
        }
        public void Dispose()
        {
            retry.Dispose();
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presented, 0);
            Dispatcher.UIThread.Post(() => owner.output.Text = "");
            gpu_close(handle);
        }
    }
}
