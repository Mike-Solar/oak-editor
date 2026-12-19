namespace Quercus;

public sealed unsafe partial class EditorSession
{
    /// <summary>Inspect only the library schema. Does not create or migrate the file.</summary>
    public static bool IsLibrary(string path)
    {
        var bytes = Utf8.GetBytes(Path.GetFullPath(path));
        fixed (byte* p = bytes)
            return Native.storage_is_sqlite_library(p, (nuint)bytes.Length) != 0;
    }

    internal static byte[] LibraryUri(string path)
    {
        var absolute = Path.GetFullPath(path);
        if (absolute.Contains('?')) throw new ArgumentException("Ambiguous library path", nameof(path));
        return Utf8.GetBytes("quercusdb+sqlite://" + absolute);
    }

    /// <summary>Open an existing project by UUID in an explicit working copy.
    /// The engine may migrate the database, so supply a backed-up copy.</summary>
    public static EditorSession OpenLibraryProject(string path, string uuid)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(uuid);
        if (uuid.IndexOfAny(['?', '&', '#', '\0']) >= 0)
            throw new ArgumentException("Ambiguous project identifier", nameof(uuid));
        var uri = LibraryUri(path);
        if (!IsLibrary(path)) throw new InvalidDataException("Expected an existing Quercus library");
        var id = Utf8.GetBytes(uuid);
        int status = 0;
        fixed (byte* root = uri, row = id)
        {
            nint address = Native.editor_open_project_from_library_uri(root, (nuint)uri.Length,
                row, (nuint)id.Length, &status);
            return new(address, status);
        }
    }
}
