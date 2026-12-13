using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

// Verify the ALAC QuickTime atom opens with the FFmpeg ALAC decoder.
unsafe class Program
{
    static void Main()
    {
        ffmpeg.RootPath = @"D:\我的工作\其他项目\手机投屏\libs\ffmpeg";

        var cookie = BuildAtom();
        Console.WriteLine("cookie: " + BitConverter.ToString(cookie));

        var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_ALAC);
        var ctx = ffmpeg.avcodec_alloc_context3(codec);
        ctx->extradata_size = cookie.Length;
        ctx->extradata = (byte*)ffmpeg.av_mallocz((ulong)(cookie.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
        Marshal.Copy(cookie, 0, (IntPtr)ctx->extradata, cookie.Length);

        var ret = ffmpeg.avcodec_open2(ctx, codec, null);
        Console.WriteLine($"ALAC atom 36B -> open2 {ret} ({(ret == 0 ? "OK" : "fail")})");
        if (ret == 0)
        {
            Console.WriteLine($"   channels={ctx->ch_layout.nb_channels} sample_fmt={ctx->sample_fmt}");
        }
        ffmpeg.avcodec_free_context(&ctx);
    }

    static byte[] BuildAtom()
    {
        var cookie = new byte[36];
        void PutBE(int offset, int value, int size)
        {
            for (var i = 0; i < size; i++) cookie[offset + i] = (byte)((value >> (8 * (size - 1 - i))) & 0xff);
        }
        PutBE(0, 36, 4);           // atom size
        PutBE(4, 0x616C6163, 4);   // tag "alac"
        PutBE(8, 0, 4);            // version
        PutBE(12, 352, 4);         // samples per frame
        cookie[16] = 0;            // compat version
        cookie[17] = 16;           // sample size
        cookie[18] = 40;           // history mult
        cookie[19] = 10;           // initial history
        cookie[20] = 14;           // rice limit
        cookie[21] = 2;            // channels
        PutBE(22, 255, 2);         // max run
        PutBE(24, 0, 4);           // max frame size
        PutBE(28, 0, 4);           // avg bitrate
        PutBE(32, 44100, 4);       // sample rate
        return cookie;
    }
}
