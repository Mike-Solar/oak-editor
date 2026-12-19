using System.Runtime.InteropServices;
using System.Text;

internal static unsafe partial class Program
{
    [LibraryImport(Engine)] private static partial nint quercus_codec_decoder_open(byte* id, nuint size, byte* file, nuint length, int index);
    [LibraryImport(Engine)] private static partial void quercus_codec_decoder_release(nint decoder);
    [LibraryImport(Engine)] private static partial nint quercus_codec_retrieve_params_new();
    [LibraryImport(Engine)] private static partial byte quercus_codec_retrieve_params_set_stream(nint options, byte* file, nuint length, int index);
    [LibraryImport(Engine)] private static partial void quercus_codec_retrieve_params_release(nint options);
    [LibraryImport(Engine)] private static partial nint quercus_codec_decoder_retrieve_video_frame(nint decoder, nint options);
    [LibraryImport(Engine)] private static partial int quercus_codec_frame_format(nint frame);
    [LibraryImport(Engine)] private static partial int quercus_codec_frame_width(nint frame);
    [LibraryImport(Engine)] private static partial int quercus_codec_frame_height(nint frame);
    [LibraryImport(Engine)] private static partial int quercus_codec_frame_channel_count(nint frame);
    [LibraryImport(Engine)] private static partial int quercus_codec_frame_linesize_bytes(nint frame);
    [LibraryImport(Engine)] private static partial nuint quercus_codec_frame_allocated_size(nint frame);
    [LibraryImport(Engine)] private static partial float* quercus_codec_frame_data(nint frame);
    [LibraryImport(Engine)] private static partial void quercus_codec_frame_release(nint frame);

    // Use only the first decoded row to limit the luminance of the displayed test.
    static void DecodeRamp(string filename)
    {
        var path = Encoding.UTF8.GetBytes(Path.GetFullPath(filename));
        nint decoder = 0, options = 0, frame = 0;
        try
        {
            fixed (byte* id = "ffmpeg"u8, file = path)
            {
                decoder = quercus_codec_decoder_open(id, 6, file, (nuint)path.Length, 0);
                options = quercus_codec_retrieve_params_new();
                if (decoder == 0 || options == 0 ||
                    quercus_codec_retrieve_params_set_stream(options, file, (nuint)path.Length, 0) == 0)
                    throw new InvalidDataException("Cannot open ramp");
            }
            frame = quercus_codec_decoder_retrieve_video_frame(decoder, options);
            const int f32 = 4, rowBytes = 1024 * 4 * sizeof(float);
            if (frame == 0 || quercus_codec_frame_format(frame) != f32 ||
                quercus_codec_frame_channel_count(frame) != 4 ||
                quercus_codec_frame_width(frame) != 1024 || quercus_codec_frame_height(frame) != 32 ||
                quercus_codec_frame_linesize_bytes(frame) < rowBytes ||
                quercus_codec_frame_allocated_size(frame) < rowBytes)
                throw new InvalidDataException("Expected 1024x32 F32 RGBA");
            float* data = quercus_codec_frame_data(frame);
            if (data == null) throw new InvalidDataException("No CPU pixels");
            var codes = new uint[1024];
            for (int x = 0; x < 1024; ++x)
            {
                Near(data[4 * x + 3], 1);
                for (int c = 0; c < 3; ++c)
                {
                    float v = data[4 * x + c];
                    Near(v, x / 1023f, .499f / 1023);
                    codes[x] |= (uint)Math.Round(v * 1023) << (20 - c * 10);
                }
            }
            WriteFrame("pq", codes);
        }
        finally
        {
            if (frame != 0) quercus_codec_frame_release(frame);
            if (options != 0) quercus_codec_retrieve_params_release(options);
            if (decoder != 0) quercus_codec_decoder_release(decoder);
        }
    }
}
