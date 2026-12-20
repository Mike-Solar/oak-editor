using Quercus;
using System.Runtime.InteropServices;

// Compare working RGB before the editor's display transform with oak-cli PPM.
internal static class RustParity
{
    public static unsafe void Run(string directory)
    {
        string file = Path.Combine(directory, "剪辑.ove");
        try
        {
            using (var edit = EditorSession.Create())
            {
                var seq = edit.CreateSequence("Parity", 64, 32, new(30, 1));
                edit.SelectSequence(seq);
                edit.PlaceLinked(edit.Import(Path.Combine(directory, "red.mkv")), 3, 15);
                edit.PlaceLinked(edit.Import(Path.Combine(directory, "blue.mkv")), 15, 30);
                using var stream = File.Open(file, FileMode.CreateNew, FileAccess.Write);
                stream.Write(edit.CaptureOve());
            }
            byte[] bytes = File.ReadAllBytes(file);
            using var reopened = EditorSession.RestoreOve(bytes);
            var sequence = reopened.VideoSequences().Single();
            var mix = reopened.MixAsync(sequence.Id, 0, 48000).GetAwaiter().GetResult();
            using var audio = File.Open(Path.Combine(directory, "mix.s16"), FileMode.CreateNew);
            var pcm = new short[mix.Length];
            for (int i = 0; i < mix.Length; i++)
            {
                if (!float.IsFinite(mix[i])) throw new Exception("Nonfinite audio");
                pcm[i] = (short)(Math.Clamp(mix[i], -1, 1) * 32767);
            }
            audio.Write(MemoryMarshal.AsBytes(pcm.AsSpan()));
            int version = 0, error = 0;
            fixed (byte* data = bytes)
            {
                using var project = new ProjectHandle(Native.project_load_from_bytes(data, (nuint)bytes.Length, &version, &error));
                if (project.IsInvalid) throw new Exception($"Reopen failed {error}");
                var root = Native.project_root(project);
                var seq = Native.folder_child_at(project, root, 0);
                int w = 0, h = 0;
                if (Native.sequence_geometry(project, seq, &w, &h) == 0 || w != 64 || h != 32)
                    throw new Exception("Unexpected sequence geometry");
                var rgba = new float[w * h * 4];
                using var video = File.Open(Path.Combine(directory, "frames.rgb"), FileMode.CreateNew);
                fixed (float* p = rgba)
                for (int frame = 0; frame < 30; frame++)
                {
                    if (Native.render_frame_f32(project, seq, new(frame, 30), w, h, p, (nuint)rgba.Length) != rgba.Length)
                        throw new Exception($"Frame {frame} failed");
                    for (int i = 0; i < rgba.Length; i++)
                    {
                        if (!float.IsFinite(rgba[i])) throw new Exception("Nonfinite video");
                        if (i % 4 != 3) video.WriteByte((byte)(Math.Clamp(rgba[i], 0, 1) * 255 + .5f));
                    }
                }
            }
        }
        finally { if (!EngineLifetime.Shutdown()) throw new Exception("Parity shutdown"); }
    }
}
