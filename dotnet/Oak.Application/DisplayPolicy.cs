namespace Oak.Application;

/// <summary>Only one stage owns the display transform. On macOS Avalonia
/// does not expose an untagged pass-through layer. Leave that to ColorSync.</summary>
public enum DisplayHost { Wayland, X11, Windows, MacOS, Other }

public static class DisplayPolicy
{
    public static bool UseProfile(DisplayHost host, bool acm, bool enabled) =>
        enabled && (host == DisplayHost.X11 || (host == DisplayHost.Windows && !acm));

    public static DisplayHost Host => OperatingSystem.IsWindows() ? DisplayHost.Windows
        : OperatingSystem.IsMacOS() ? DisplayHost.MacOS
        : !OperatingSystem.IsLinux() ? DisplayHost.Other
        : !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("WAYLAND_DISPLAY")) ||
          string.Equals(Environment.GetEnvironmentVariable("XDG_SESSION_TYPE"), "wayland", StringComparison.OrdinalIgnoreCase)
            ? DisplayHost.Wayland : DisplayHost.X11;
}
