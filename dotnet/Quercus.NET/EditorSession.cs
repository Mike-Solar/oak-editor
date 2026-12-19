using Microsoft.Win32.SafeHandles;
using System.Text;

namespace Quercus;

internal sealed class SessionHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal SessionHandle(nint address) : base(true) => SetHandle(address);
    protected override bool ReleaseHandle()
    {
        Native.editor_release(handle);
        return true;
    }
}

internal sealed class ProjectHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    internal ProjectHandle(nint address) : base(true) => SetHandle(address);
    protected override bool ReleaseHandle()
    {
        Native.project_release(handle);
        return true;
    }
}

public readonly record struct Sequence(ulong Id, string Name, int Width, int Height, Rational FrameRate);

/// <summary>Single-threaded editing session. Dispose on the creating thread.</summary>
public sealed unsafe class EditorSession : IDisposable
{
    private readonly int owner = Environment.CurrentManagedThreadId;
    private readonly SessionHandle session;
    private readonly ProjectHandle project;
    private static readonly UTF8Encoding Utf8 = new(false, true);
    public int VersionInfo { get; }

    private EditorSession(nint address, int versionInfo)
    {
        if (address == 0) throw new InvalidDataException($"Cannot open project ({versionInfo})");
        VersionInfo = versionInfo;
        session = new(address);
        project = new(Native.editor_project(session));
        if (project.IsInvalid)
        {
            session.Dispose();
            throw new InvalidOperationException("Missing editor project");
        }
    }

    public static EditorSession Create() => new(Native.editor_new(), 0);

    public static EditorSession Open(string path)
    {
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        int version = 0;
        fixed (byte* p = bytes)
        {
            nint address = Native.editor_open(p, (nuint)bytes.Length, &version);
            return new(address, version);
        }
    }

    private void CheckThread()
    {
        if (owner != Environment.CurrentManagedThreadId)
            throw new InvalidOperationException("Access from another thread");
    }

    private void CheckAccess()
    {
        CheckThread();
        ObjectDisposedException.ThrowIf(session.IsClosed, this);
    }

    public void Dispose()
    {
        CheckThread();
        project.Dispose();
        session.Dispose();
    }

    public void Save(string path)
    {
        CheckAccess();
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        fixed (byte* p = bytes)
        {
            int code = Native.editor_save(session, p, (nuint)bytes.Length, 0);
            if (code != 0) throw new IOException($"Cannot save project ({code})");
        }
    }

    public ulong CreateSequence(string name)
    {
        CheckAccess();
        ArgumentException.ThrowIfNullOrWhiteSpace(name);
        var bytes = Utf8.GetBytes(name);
        fixed (byte* p = bytes)
        {
            ulong id = Native.editor_create_sequence(session, p, (nuint)bytes.Length);
            if (Native.node_id_is_valid(id) == 0) throw new InvalidOperationException("Cannot create sequence");
            return id;
        }
    }

    public void SelectSequence(ulong id)
    {
        CheckAccess();
        if (Native.editor_set_current_sequence(session, id) == 0)
            throw new ArgumentException("Cannot select sequence", nameof(id));
    }

    public ulong? CurrentSequence
    {
        get
        {
            CheckAccess();
            var id = Native.editor_current_sequence(session);
            return Native.node_id_is_valid(id) != 0 ? id : null;
        }
    }

    public void SetVideoFormat(ulong id, int width, int height, int numerator, int denominator)
    {
        CheckAccess();
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(numerator);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(denominator);
        if (Native.sequence_set_video_params(project, id, width, height, numerator, denominator) == 0)
            throw new InvalidOperationException("Cannot set sequence video format");
    }

    public IReadOnlyList<Sequence> VideoSequences()
    {
        CheckAccess();
        var result = new List<Sequence>();
        int count = Native.project_node_count(project);
        if (count < 0) throw new InvalidDataException("Invalid node count");
        for (int index = 0; index < count; ++index)
        {
            ulong id = Native.project_node_at(project, index);
            int w, h;
            if (Native.sequence_geometry(project, id, &w, &h) == 0) continue;
            int length = Native.node_label(project, id, null, 0);
            if (length < 0) throw new InvalidDataException("Missing node label");
            var bytes = new byte[checked(length + 1)];
            fixed (byte* p = bytes)
                if (Native.node_label(project, id, p, (nuint)bytes.Length) != length)
                    throw new InvalidDataException("Node label changed");
            result.Add(new(id, Utf8.GetString(bytes, 0, length), w, h, Native.sequence_frame_rate(project, id)));
        }
        return result;
    }
}
