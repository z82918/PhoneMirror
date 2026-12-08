using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace PhoneMirror.Media
{
    /// <summary>
    /// Locates the FFmpeg native libraries and initializes the decoder.
    /// </summary>
    public static unsafe class FFmpegLoader
    {
        private static bool _initialized;

        /// <summary>
        /// Initialize FFmpeg. dllDirectory may be null to search the executable directory.
        /// </summary>
        public static void Initialize(string dllDirectory = null)
        {
            if (_initialized) return;

            dllDirectory ??= Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "ffmpeg");
            if (!Directory.Exists(dllDirectory))
            {
                dllDirectory = AppDomain.CurrentDomain.BaseDirectory;
            }

            ffmpeg.RootPath = dllDirectory;

            // Probe all expected libraries - throws with a clear message if missing
            ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);

            _initialized = true;
        }
    }

    /// <summary>
    /// H.264 decoder (Annex-B frames in, BGRA bitmap frames out) built on
    /// libavcodec + libswscale.
    /// </summary>
    public sealed unsafe class H264VideoDecoder : IDisposable
    {
        private readonly AVCodecContext* _ctx;
        private readonly AVFrame* _frame;
        private readonly AVPacket* _packet;
        private SwsContext* _sws;
        private int _swsSrcW, _swsSrcH;

        public H264VideoDecoder()
        {
            FFmpegLoader.Initialize();

            var codec = ffmpeg.avcodec_find_decoder(AVCodecID.AV_CODEC_ID_H264);
            if (codec == null)
            {
                throw new InvalidOperationException("H.264 decoder not found in FFmpeg runtime.");
            }

            _ctx = ffmpeg.avcodec_alloc_context3(codec);
            _ctx->thread_count = 0; // auto multi-threading

            if (ffmpeg.avcodec_open2(_ctx, codec, null) < 0)
            {
                throw new InvalidOperationException("Failed to open H.264 decoder.");
            }

            _frame = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
        }

        /// <summary>
        /// Decode one Annex-B H.264 frame. Returns BGRA pixel data (stride = width*4).
        /// Returns false when the frame could not be decoded yet (no output).
        /// </summary>
        public bool TryDecodeFrame(byte[] annexB, out byte[] bgra, out int width, out int height)
        {
            bgra = null;
            width = height = 0;

            if (ffmpeg.av_new_packet(_packet, annexB.Length) < 0)
            {
                return false;
            }
            fixed (byte* pSrc = annexB)
            {
                Buffer.MemoryCopy(pSrc, _packet->data, annexB.Length, annexB.Length);
            }
            _packet->pts = ffmpeg.AV_NOPTS_VALUE;
            _packet->dts = ffmpeg.AV_NOPTS_VALUE;

            if (ffmpeg.avcodec_send_packet(_ctx, _packet) < 0)
            {
                ffmpeg.av_packet_unref(_packet);
                return false;
            }
            ffmpeg.av_packet_unref(_packet);

            var ret = ffmpeg.avcodec_receive_frame(_ctx, _frame);
            if (ret != 0)
            {
                return false;
            }

            width = _frame->width;
            height = _frame->height;

            _sws = ffmpeg.sws_getCachedContext(_sws, width, height, (AVPixelFormat)_frame->format,
                width, height, AVPixelFormat.AV_PIX_FMT_BGRA,
                2 /* SWS_BILINEAR */, null, null, null);
            if (_sws == null)
            {
                throw new InvalidOperationException("Failed to create swscale context.");
            }

            bgra = new byte[width * height * 4];
            fixed (byte* pDst = bgra)
            {
                byte*[] srcData = { _frame->data[0], _frame->data[1], _frame->data[2], _frame->data[3] };
                int[] srcLinesize = { _frame->linesize[0], _frame->linesize[1], _frame->linesize[2], _frame->linesize[3] };
                byte*[] dstData = { pDst, null, null, null };
                int[] dstLinesize = { width * 4, 0, 0, 0 };

                ffmpeg.sws_scale(_sws, srcData, srcLinesize, 0, height, dstData, dstLinesize);
            }

            ffmpeg.av_frame_unref(_frame);
            return true;
        }

        public void Dispose()
        {
            var frame = _frame;
            ffmpeg.av_frame_free(&frame);
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            ffmpeg.sws_freeContext(_sws);
            var ctx = _ctx;
            ffmpeg.avcodec_free_context(&ctx);
        }
    }
}
