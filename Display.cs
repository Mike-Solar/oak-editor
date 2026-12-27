using Avalonia;
using Oak.Application;
using Quercus;
using System.Runtime.InteropServices;

namespace OakEffects;

public sealed partial class MainWindow
{
    DisplayProfile? profile;
    bool unavailable;
#if OAK_WAYLAND
    WaylandPreview? surface;
#endif
    bool UsePlane => App.NativeWayland && !unavailable && !vm.Empty && !Paths.IsVisible && OutputChoice.SelectedIndex != 2;
    static bool CanProfile => DisplayPolicy.UseProfile(DisplayPolicy.Host, DisplayProfile.WindowsAcm, true);
    void SetupDisplay()
    {
        OutputChoice.IsEnabled = App.NativeWayland;
        OutputChoice.SelectedIndex = App.NativeWayland ? 0 : 2;
        OutputChoice.SelectionChanged += (_, _) => { unavailable = false; RefreshDisplay(); };
        LoadIcc.IsEnabled = CanProfile;
        Activated += (_, _) =>
        {
            LoadIcc.IsEnabled = CanProfile;
            if (!CanProfile && profile != null)
                SetProfile(null);
        };
        SystemColor.Click += (_, _) => SetProfile(null);
        LoadIcc.Click += async (_, _) =>
        {
            try
            {
                if (await Pick(L.T("Load display ICC…"), "*.icc", "*.icm", "*.ICC", "*.ICM") is { } path)
                    SetProfile(path);
            }
            catch (Exception error) { vm.Status = error.Message; }
        };
        ProfileName.Text = L.T("System / pass-through");
#if OAK_WAYLAND
        if (!App.NativeWayland)
            return;
        surface = new(mode => Signal.Text = mode == 10 ? "HDR10 · PQ" : "SDR · Auto");
        surface.Plane.Failed += error =>
        {
            if (closed || unavailable)
                return;
            unavailable = true;
            vm.Status = error.Message;
            RefreshDisplay();
        };
        SurfaceHost.Children.Add(surface.Plane);
        SurfaceHost.SizeChanged += (_, _) => surface.Fit(SurfaceHost.Bounds.Size);
        Paths.PropertyChanged += (_, e) => { if (e.Property == IsVisibleProperty) RefreshDisplay(); };
#endif
    }

    void RefreshDisplay()
    {
        if (!UsePlane)
            HidePlane();
        Signal.Text = "";
        Request();
    }

    void HidePlane()
    {
#if OAK_WAYLAND
        surface?.Hide();
#endif
        Viewer.IsVisible = true;
    }

    void SetProfile(string? path)
    {
        var next = path != null && CanProfile ? DisplayProfile.Open(path) : null;
        profile?.Dispose();
        profile = next;
        ProfileName.Text = profile == null ? L.T("System / pass-through") : Path.GetFileName(path);
        RefreshDisplay();
    }

    byte[] ApplyProfile(byte[] rgba)
    {
        if (profile == null || !CanProfile)
            return rgba;
        byte[] copy = (byte[])rgba.Clone();
        static void Swap(byte[] data)
        {
            for (int i = 0; i < data.Length; i += 4)
                (data[i], data[i + 2]) = (data[i + 2], data[i]);
        }
        Swap(copy);
        profile.Apply(MemoryMarshal.Cast<byte, int>(copy.AsSpan()));
        Swap(copy);
        return copy;
    }

    internal void CheckDisplay(string? path)
    {
        Opened += async (_, _) =>
        {
            try
            {
                vm.Open(System.Text.Encoding.UTF8.GetBytes(Demo.Project().ToJsonString()), "Preview", false);
                if (path != null)
                {
                    SetProfile(path);
                    byte[] sample = [210, 50, 40, 255];
                    if (profile == null || ApplyProfile(sample).SequenceEqual(sample) || sample[0] != 210)
                        throw new InvalidOperationException("ICC check failed");
                }
                async Task Check(bool native)
                {
                    for (int i = 0; i < 100 && string.IsNullOrEmpty(Signal.Text); i++)
                        await Task.Delay(100);
                    Console.WriteLine($"Display {Signal.Text} {ProfileName.Text} {vm.Error}");
                    if (string.IsNullOrEmpty(Signal.Text) || Viewer.IsVisible == native)
                        throw new InvalidOperationException("Unexpected display path");
                }
                await Check(App.NativeWayland);
                if (App.NativeWayland)
                {
                    if (LoadIcc.IsEnabled)
                        throw new InvalidOperationException("Wayland ICC enabled");
                    OutputChoice.SelectedIndex = 1;
                    await Check(true);
                    Paths.IsVisible = true;
                    await Check(false);
                    Paths.IsVisible = false;
                    OutputChoice.SelectedIndex = 0;
                    await Check(true);
                }
            }
            catch (Exception ex) { Console.Error.WriteLine(ex); App.DisplayFailure = true; }
            finally { confirmed = true; Close(); }
        };
    }
}
