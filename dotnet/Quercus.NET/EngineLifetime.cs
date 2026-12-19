namespace Quercus;

/// <summary>Process-wide teardown. All editor sessions must be closed first.</summary>
public static class EngineLifetime
{
    /// <summary>Called only at final process exit. The GPU cannot be restarted.</summary>
    public static bool Shutdown()
    {
        Native.render_manager_shutdown();
        if (EditorSession.OpenFxEnabled) Native.ofx_shutdown();
        return Native.render_gpu_shutdown() != 0;
    }
}
