using Quercus;
using System.Runtime.InteropServices;

static void Expect<T>(Action action) where T : Exception
{
    try { action(); }
    catch (T) { return; }
    throw new Exception($"Expected {typeof(T).Name}");
}

if (Marshal.SizeOf<Rational>() != 16 || Marshal.OffsetOf<Rational>("Denominator") != 8)
    throw new Exception("Rational layout");
var dir = Directory.CreateTempSubdirectory("oak-sdk-");
try
{
    var file = Path.Combine(dir.FullName, "剪辑 🎬.ove");
    const string name = "素材 · 序列一 🎬";
    Expect<InvalidDataException>(() => EditorSession.Open(file).Dispose());
    using var session = EditorSession.Create();
    Expect<ArgumentException>(() => session.CreateSequence(" "));
    Task.Run(() => Expect<InvalidOperationException>(() => session.VideoSequences())).GetAwaiter().GetResult();
    ulong id = session.CreateSequence(name);
    session.SelectSequence(id);
    if (session.CurrentSequence != id) throw new Exception("Selection");
    Expect<ArgumentOutOfRangeException>(() => session.SetVideoFormat(id, 1920, 1080, 30, 0));
    session.SetVideoFormat(id, 3840, 2160, 30000, 1001);
    void Verify(EditorSession editor)
    {
        var s = editor.VideoSequences().Single(v => v.Name == name);
        if (s.Width != 3840 || s.Height != 2160 ||
            s.FrameRate.Numerator != 30000 || s.FrameRate.Denominator != 1001)
            throw new Exception($"Unexpected sequence {s.Width}x{s.Height} {s.FrameRate.Numerator}/{s.FrameRate.Denominator}");
    }
    Verify(session);
    session.Save(file);
    session.Dispose();
    Expect<ObjectDisposedException>(() => session.VideoSequences());
    using var reopened = EditorSession.Open(file);
    Verify(reopened);
    Console.WriteLine("PASS: Unicode project and sequence, 4K 30000/1001, save/reopen and ownership checks");
}
finally { dir.Delete(true); }
