using System.Runtime.InteropServices;
using Avalonia.Platform;
using Oak.Application;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;
using Avalonia.Media.Imaging;
using Quercus;

internal sealed class WindowBackend
{
    public static bool SdrOnly => true;
    public AppBuilder Configure(AppBuilder builder)
    {
        if (OperatingSystem.IsWindows())
            NativeLibrary.SetDllImportResolver(typeof(LibrarySnapshot).Assembly,
                (name, assembly, _) => name == "sqlite3"
                    ? NativeLibrary.Load("winsqlite3.dll", assembly, DllImportSearchPath.System32) : 0);
        return builder.UsePlatformDetect().UseHarfBuzz();
    }
    public void Stop() { }

    internal static void CheckSdr()
    {
        float[] pq = [.58069f, .58069f, .58069f, 1];
        var result = EditorSession.MapToSdr(new(1, 1, true, pq), new float[4]);
        int pixel = ThumbnailPixels.Pack(result)[0];
        foreach (int shift in new[] { 0, 8, 16 })
            if (((pixel >> shift) & 255) is < 236 or > 244) throw new Exception("PQ reference white");
        Console.WriteLine("DESKTOP_SDR_OK");
    }
}

internal sealed partial class Viewer
{
    private readonly DesktopPlane plane;
    private DesktopPlane CreatePlane() => new(this);

    // SDR compositor path. A rendered tag marks submission to Avalonia, not hardware scanout.
    private sealed class DesktopPlane(Viewer owner) : Control
    {
        private WriteableBitmap? bitmap;
        internal int Sample()
        {
            using var data = bitmap!.Lock();
            return Marshal.ReadInt32(data.Address) & 0xffffff;
        }
        private Picture? current;
        private float[]? scratch;
        private readonly int[] packed = new int[W * H];
        internal event Action<Exception>? Failed;
        internal void RequestFrame() => InvalidateVisual();
        internal void RequestVideoFrame() => InvalidateVisual();

        public override void Render(DrawingContext context)
        {
            var picture = owner.image;
            if (picture == null) return;
            if (current != picture)
            {
                try
                {
                    var frame = picture.Frame;
                    if (frame.IsPq) frame = EditorSession.MapToSdr(frame, scratch ??= new float[W * H * 4]);
                    ThumbnailPixels.Pack(frame, packed);
                    bitmap ??= new WriteableBitmap(new(W, H), new(96, 96), PixelFormat.Bgra8888, AlphaFormat.Opaque);
                    using var buffer = bitmap.Lock();
                    for (int y = 0; y < H; y++)
                        Marshal.Copy(packed, y * W, buffer.Address + y * buffer.RowBytes, W);
                    current = picture;
                }
                catch (Exception error)
                {
                    Avalonia.Threading.Dispatcher.UIThread.Post(() =>
                    {
                        if (owner.image == picture) Failed?.Invoke(error);
                    });
                    return;
                }
            }
            context.DrawImage(bitmap!, new Rect(Bounds.Size));
            Volatile.Write(ref owner.shown, picture);
            Volatile.Write(ref owner.presented, picture.Tag);
        }

        protected override void OnDetachedFromVisualTree(VisualTreeAttachmentEventArgs e)
        {
            bitmap?.Dispose();
            bitmap = null;
            current = null;
            Volatile.Write(ref owner.shown, null);
            Volatile.Write(ref owner.presented, 0);
            base.OnDetachedFromVisualTree(e);
        }
    }
}
