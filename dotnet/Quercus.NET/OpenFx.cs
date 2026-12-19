namespace Quercus;

public sealed unsafe partial class EditorSession
{
    public static bool OpenFxEnabled { get; private set; }

    /// <summary>Call at startup on the editor thread for trusted plugin directories.
    /// Only rendering is isolated. Discovery and instance creation execute in this process.</summary>
    public static int EnableOpenFx(string worker)
    {
        if (OpenFxEnabled || videoEffects.IsValueCreated)
            throw new InvalidOperationException("Initialize OpenFX before reading the effects library");
        if (!Path.IsPathFullyQualified(worker) || !File.Exists(worker)) throw new FileNotFoundException(worker);
        var path = Utf8.GetBytes(worker);
        fixed (byte* p = path)
            if (Native.render_manager_init_ofx_worker(p, (nuint)path.Length) == 0)
                throw new InvalidOperationException("Cannot start OpenFX render worker");
        try
        {
            // Use identical standard directories and inherited OFX_PLUGIN_PATH in both processes.
            if (Native.ofx_scan() < 0) throw new IOException("Cannot scan OpenFX plugins");
            int count = Native.ofx_register_plugin_nodes();
            if (count < 0) throw new InvalidOperationException("Cannot register OpenFX effects");
            OpenFxEnabled = true;
            return count;
        }
        catch
        {
            Native.render_manager_shutdown();
            Native.ofx_shutdown();
            throw;
        }
    }

    private static void AddOpenFx(List<EffectType> types)
    {
        if (!OpenFxEnabled) return;
        int count = Native.effect_factory_dynamic_count();
        var known = types.Select(t => t.Id).ToHashSet();
        for (int i = 0; i < count; i++)
        {
            string context = GraphText((p, n) => Native.effect_factory_dynamic_sub_category_at(i, p, n));
            if (context is "Transition" or "Generator") continue;
            string id = GraphText((p, n) => Native.effect_factory_dynamic_type_id_at(i, p, n));
            string name = GraphText((p, n) => Native.effect_factory_dynamic_name_at(i, p, n));
            if (known.Add(id)) types.Add(new(id, $"OFX · {name} ({context})"));
        }
    }

    public double PublishOpenFxProject(ulong? sequence)
    {
        CheckAccess();
        if (!OpenFxEnabled) return 0;
        OfxProjectMetadata m;
        if (sequence is not ulong id || Native.ofx_sequence_metadata(project, id, 1, &m) == 0)
        {
            Native.ofx_clear_viewer();
            Native.ofx_set_project_metadata(1920, 1080, 0, 0, 1920, 1080, 1, 24, 1, 1);
            return 0;
        }
        Native.ofx_set_project_metadata(m.width, m.height, m.offset_x, m.offset_y, m.extent_width,
            m.extent_height, m.pixel_aspect_ratio, m.frame_rate, m.effect_duration, m.interactive);
        return m.effect_duration;
    }

    public static void PublishOpenFxTime(double seconds, double duration)
    {
        if (OpenFxEnabled) Native.ofx_set_viewer_time(seconds, 0, duration);
    }

    public static double? TakeOpenFxSeek()
    {
        double time;
        return OpenFxEnabled && Native.ofx_take_viewer_seek(&time) != 0 && double.IsFinite(time) ? time : null;
    }
}
