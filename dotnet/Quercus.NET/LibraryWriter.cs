namespace Quercus;

public enum WriterOperation { Acquire, Renew, Release }
public readonly record struct BusyWriter(string Owner, long SecondsLeft);

public sealed unsafe partial class EditorSession
{
    /// <summary>Use a fresh random ID on every acquire. Heartbeats and
    /// release are fenced by the database and cannot displace another writer.</summary>
    public static BusyWriter? WriterLease(string path, LibraryRevision expected, Guid session,
        string owner, WriterOperation operation)
    {
        if (session == Guid.Empty || owner.Length == 0 || owner.Any(char.IsControl) || Utf8.GetByteCount(owner) > 256)
            throw new ArgumentException("Invalid session or display name");
        if (!IsLibraryRoot(path)) throw new InvalidDataException("Missing project library");
        byte[] uri = LibraryUri(path), key = Utf8.GetBytes(expected.Uuid), token = Utf8.GetBytes(session.ToString("N"));
        byte[] label = Utf8.GetBytes(owner), output = new byte[257];
        long seconds;
        fixed (byte* root = uri, id = key, writer = token, name = label, holder = output)
            seconds = Native.storage_library_lease(root, (nuint)uri.Length, id, (nuint)key.Length,
                expected.Row, expected.Sequence, writer, (nuint)token.Length, name, (nuint)label.Length,
                (int)operation, holder, (nuint)output.Length);
        if (seconds < 0) throw new IOException($"Writer lease rejected ({seconds})");
        if (seconds == 0) return null;
        return new(Utf8.GetString(output, 0, Array.IndexOf(output, (byte)0)), seconds);
    }
}
