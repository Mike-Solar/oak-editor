using Oak.Application;
using Xunit;

namespace Oak.Application.Tests;

public class DisplayPolicyTests
{
    [Theory]
    [InlineData(DisplayHost.Windows, true, true, false)]
    [InlineData(DisplayHost.Windows, false, true, true)]
    [InlineData(DisplayHost.Windows, false, false, false)]
    [InlineData(DisplayHost.Wayland, false, true, false)]
    [InlineData(DisplayHost.X11, false, true, true)]
    [InlineData(DisplayHost.X11, false, false, false)]
    [InlineData(DisplayHost.MacOS, false, true, false)]
    [InlineData(DisplayHost.Other, false, true, false)]
    public void OnlyMapUnmanagedSurfaces(DisplayHost host, bool acm, bool enabled, bool expected) =>
        Assert.Equal(expected, DisplayPolicy.UseProfile(host, acm, enabled));
}
