using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

// Try several AAC-ELD AudioSpecificConfig candidates against the real
// FFmpeg decoder to find which one avcodec_open2 accepts.
unsafe class Program
{
    static void Main()
    {
        ffmpeg.RootPath = @"D:\我的工作\其他项目\手机投屏\libs\ffmpeg";

        byte[][] candidates =
        {
            new byte[] { 0xF8, 0xE8, 0x54, 0x20 }, // escape AOT39, sbr=1, full ELD cfg
            new byte[] { 0xF8, 0xE8, 0x50, 0x00 },
            new byte[] { 0xF8, 0xE8, 0x50, 0x20 },
            new byte[] { 0xF8, 0xE8, 0x40, 0x00 },
            new byte[] { 0xF8, 0xE8, 0x20, 0x00 },
            new byte[] { 0xF8, 0xE8, 0x00, 0x00 },
            new byte[] { 0xF8, 0xE8 },             // minimal: AOT39 only
            new byte[] { 0x12, 0x10 },             // AAC-LC 44100 stereo (sanity check)
        };

        foreach (var cand in candidates)
        {
            var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_AAC);
            var ctx = ffmpeg.avcodec_alloc_context3(codec);
            ctx->extradata_size = cand.Length;
            ctx->extradata = (byte*)ffmpeg.av_mallocz((ulong)(cand.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
            Marshal.Copy(cand, 0, (IntPtr)ctx->extradata, cand.Length);

            var ret = ffmpeg.avcodec_open2(ctx, codec, null);
            Console.WriteLine($"ASC {string.Join(" ", cand.Select(b => b.ToString("X2")))} -> open2 {ret} ({err(ret)})");

            if (ret == 0)
            {
                // Also verify config parse results
                Console.WriteLine($"   sample_rate={ctx->sample_rate} ch={ctx->ch_layout.nb_channels} fmt={ctx->sample_fmt}");
            }
            ffmpeg.avcodec_free_context(&ctx);
        }
    }

    static string err(int code)
    {
        var buf = stackalloc byte[256];
        ffmpeg.av_strerror(code, buf, 256);
        return Marshal.PtrToStringAnsi((IntPtr)buf);
    }
}
