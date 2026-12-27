using Oak.Application;
using Quercus;
using System.Text;
using System.Xml.Linq;

namespace OakEffects;

// Oak journals the settings map with the rest of the project. Keep its UUID,
// graph, undo history and unrelated settings intact when committing edits.
internal sealed record LibraryCheckout(LibraryRevision Head, (ulong Volume, ulong File) FileId, byte[] Snapshot);

internal sealed class EffectsLibrary(string path)
{
    const string Payload = "oakeffects_v1";
    public static readonly EffectsLibrary Default = new(Path.Combine(LanguagePaths.Current.Data, "library.db"));
    public string Location => path;
    static XElement Settings(XDocument doc) => doc.Descendants("project").Elements("settings").Single();
    static XDocument Read(byte[] bytes) => XDocument.Load(new MemoryStream(bytes), LoadOptions.PreserveWhitespace);
    static byte[] Pack(byte[] source, string json)
    {
        var xml = Read(source);
        Settings(xml).SetElementValue(Payload, Convert.ToBase64String(Encoding.UTF8.GetBytes(json)));
        using var buffer = new MemoryStream();
        xml.Save(buffer, SaveOptions.DisableFormatting);
        return buffer.ToArray();
    }
    public static ProjectFile Decode(LibraryCheckout checkout)
    {
        var payload = Settings(Read(checkout.Snapshot)).Element(Payload)?.Value ?? throw new InvalidDataException(L.T("This entry has no effects project"));
        return Editor.ReadProject(Convert.FromBase64String(payload));
    }
    public async Task<LibraryEntry[]> List()
    {
        if (!File.Exists(path))
            return [];
        using var snapshot = await LibrarySnapshot.CreateAsync(path);
        return snapshot.Projects.ToArray();
    }
    public async Task<LibraryCheckout> Open(string uuid)
    {
        using var pin = ProjectFileIdentity.Pin(path);
        using var snapshot = await LibrarySnapshot.CreateAsync(path);
        int index = snapshot.Projects.ToList().FindIndex(e => e.Uuid == uuid);
        if (index < 0)
            throw new FileNotFoundException(L.T("Project no longer exists"));
        using var current = ProjectFileIdentity.Pin(path);
        if (!ProjectFileIdentity.Same(pin, current))
            throw new IOException(L.T("Library changed"));
        return new(snapshot.Revision(index), ProjectFileIdentity.Id(pin), snapshot.ReadProject(index));
    }
    public async Task<LibraryCheckout> Save(string name, string json, LibraryCheckout? original)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        if (original == null && !File.Exists(path))
            EditorSession.CreateEmptyLibrary(path);
        using var pin = ProjectFileIdentity.Pin(path);
        var id = ProjectFileIdentity.Id(pin);
        void Verify()
        {
            using var current = ProjectFileIdentity.Pin(path);
            if (!ProjectFileIdentity.Same(pin, current) || original != null && id != original.FileId)
                throw new IOException(L.T("Library changed"));
        }
        Verify();
        if (original == null)
        {
            using var session = EditorSession.Create();
            var uuid = EditorSession.CopyToLibrary(path, Pack(session.CaptureOve(), json), name, Verify);
            var result = await Open(uuid);
            Verify();
            if (Settings(Read(result.Snapshot)).Element(Payload)?.Value != Convert.ToBase64String(Encoding.UTF8.GetBytes(json)))
                throw new IOException(L.T("Library changed"));
            return result;
        }
        var bytes = Pack(original.Snapshot, json);
        using var project = EditorSession.RestoreOve(bytes);
        long seq = project.CommitLibrary(path, original.Head, Verify);
        return new(original.Head with
        {
            Sequence = seq
        }, id, bytes);
    }
}

public sealed partial class Editor
{
    internal LibraryCheckout? Checkout;
    internal void SavedToLibrary(LibraryCheckout checkout)
    {
        Checkout = checkout;
        SavedProject(null);
    }
}
