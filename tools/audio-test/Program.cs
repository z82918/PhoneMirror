using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

// Offline AAC-ELD decode experiment: feeds dumped real RAOP frames through
// libavcodec under a matrix of configurations and reports which one works.
unsafe class Program
{
    const string DumpDir = @"C:\Users\Administrator\AppData\Local\Temp\PhoneMirrorAudio";
    const string FfmpegDir = @"D:\我的工作\其他项目\手机投屏\libs\ffmpeg71";

    static void Main()
    {
        ffmpeg.RootPath = FfmpegDir;

        var frames = Directory.GetFiles(DumpDir, "frame_*.bin").OrderBy(f => f).ToArray();
        Console.WriteLine($"Frames in dump: {frames.Length}");
        if (frames.Length == 0) return;

        var extradata = File.ReadAllBytes(Path.Combine(DumpDir, "extradata.bin"));
        Console.WriteLine($"Extradata: {BitConverter.ToString(extradata)}");

        // Matrix: (label, extradata override, reqFmt, setLayout, setRate)
        var configs = new (string Label, byte[] Extra, AVSampleFormat? ReqFmt, bool SetLayout, bool SetRate)[]
        {
            ("baseline f8e85000 (nothing preset)", extradata,              null,                              false, false),
            ("f8e85000 request FLTP",              extradata,              AVSampleFormat.AV_SAMPLE_FMT_FLTP, false, false),
            ("f8e85000 request S16",               extradata,              AVSampleFormat.AV_SAMPLE_FMT_S16,  false, false),
            ("f8e85000 layout preset",             extradata,              null,                              true,  false),
            ("f8e85000 rate preset",               extradata,              null,                              false, true),
            ("f8e85000 layout+rate preset",        extradata,              null,                              true,  true),
            ("f8e85000 request S16 + layout+rate", extradata,              AVSampleFormat.AV_SAMPLE_FMT_S16,  true,  true),
            ("f8e85000 (7-byte padded) rate",      Pad(extradata, 7),      null,                              false, true),
            ("f8e84000 rate preset",               new byte[]{0xF8,0xE8,0x40,0x00}, null,                    false, true),
            ("f8e84000 layout+rate",               new byte[]{0xF8,0xE8,0x40,0x00}, null,                    true,  true),
            ("1210 AAC-LC rate preset",            new byte[]{0x12,0x10},  null,                              false, true),
        };

        foreach (var cfg in configs)
        {
            try
            {
                var ok = TryConfig(cfg.Label, cfg.Extra, frames, cfg.ReqFmt, cfg.SetLayout, cfg.SetRate);
                Console.WriteLine($"  => {cfg.Label}: {(ok ? "SUCCESS" : "failed")}");
            }
            catch (Exception ex)
            {
                Console.WriteLine($"  => {cfg.Label}: EXCEPTION {ex.Message}");
            }
        }
    }

    static byte[] Pad(byte[] data, int size)
    {
        var p = new byte[size];
        Array.Copy(data, p, Math.Min(data.Length, size));
        return p;
    }

    static bool TryConfig(string label, byte[] extradata, string[] frames, AVSampleFormat? reqFmt, bool setLayout, bool setRate)
    {
        var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_AAC);
        var ctx = ffmpeg.avcodec_alloc_context3(codec);
        ctx->extradata_size = extradata.Length;
        ctx->extradata = (byte*)ffmpeg.av_mallocz((ulong)(extradata.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
        Marshal.Copy(extradata, 0, (IntPtr)ctx->extradata, extradata.Length);

        if (setLayout) ffmpeg.av_channel_layout_default(&ctx->ch_layout, 2);
        if (setRate) { ctx->sample_rate = 44100; ctx->time_base.num = 1; ctx->time_base.den = 44100; }
        if (reqFmt.HasValue) ctx->request_sample_fmt = reqFmt.Value;

        var openRet = ffmpeg.avcodec_open2(ctx, codec, null);
        Console.WriteLine($"--- {label}: open2={openRet}");
        if (openRet < 0) return false;

        var frame = ffmpeg.av_frame_alloc();
        var packet = ffmpeg.av_packet_alloc();

        int decoded = 0, invalid = 0, otherErr = 0, samples = 0;

        foreach (var f in frames.Take(80))
        {
            var data = File.ReadAllBytes(f);
            if (ffmpeg.av_new_packet(packet, data.Length) < 0) continue;
            fixed (byte* p = data)
            {
                Buffer.MemoryCopy(p, packet->data, data.Length, data.Length);
            }
            packet->pts = decoded;
            packet->dts = decoded;

            var sendRet = ffmpeg.avcodec_send_packet(ctx, packet);
            ffmpeg.av_packet_unref(packet);
            if (sendRet < 0)
            {
                otherErr++;
                Console.WriteLine($"   send failed {f}: {sendRet}");
                continue;
            }

            while (true)
            {
                var ret = ffmpeg.avcodec_receive_frame(ctx, frame);
                if (ret == 0)
                {
                    decoded++;
                    samples += frame->nb_samples;
                    ffmpeg.av_frame_unref(frame);
                    continue;
                }
                if (ret == -(11) /*EAGAIN*/)
                {
                    // needs more input
                    break;
                }
                otherErr++;
                Console.WriteLine($"   recv err {f}: {ret} ({errstr(ret)})");
                invalid++;
                break;
            }
        }

        Console.WriteLine($"   decoded={decoded} totalSamples={samples} errors={otherErr}");
        ffmpeg.av_frame_free(&frame);
        ffmpeg.av_packet_free(&packet);
        ffmpeg.avcodec_free_context(&ctx);
        return decoded > 0 && samples > 0;
    }

    static string errstr(int code)
    {
        var buf = stackalloc byte[256];
        ffmpeg.av_strerror(code, buf, 256);
        return Marshal.PtrToStringAnsi((IntPtr)buf);
    }
}
