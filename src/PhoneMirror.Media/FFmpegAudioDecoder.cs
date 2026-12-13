using System;
using System.IO;
using System.Runtime.InteropServices;
using FFmpeg.AutoGen;

namespace PhoneMirror.Media
{
    /// <summary>
    /// FFmpeg-backed audio decoder implementing the AirPlay IDecoder contract.
    /// Supports AAC-ELD / AAC-main (RAOP mirror audio) and ALAC (audio-only streaming).
    /// </summary>
    public sealed unsafe class FFmpegAudioDecoder : AirPlay.IDecoder, IDisposable
    {
        private readonly AirPlay.Models.Enums.AudioFormat _format;
        private readonly AVCodecContext* _ctx;
        private readonly AVFrame* _frame;
        private readonly AVPacket* _packet;

        private int _sampleRate = 44100;
        private int _channels = 2;
        private int _bitDepth = 16;
        private int _frameLength;
        private int _dumpCount;

        private static readonly string DumpDir = Path.Combine(Path.GetTempPath(), "PhoneMirrorAudio");

        public FFmpegAudioDecoder(AirPlay.Models.Enums.AudioFormat format)
        {
            FFmpegLoader.Initialize();

            _format = format;

            try
            {
                if (Directory.Exists(DumpDir)) Directory.Delete(DumpDir, true);
                Directory.CreateDirectory(DumpDir);
            }
            catch { }

            var codecId = AVCodecID.AV_CODEC_ID_NONE;
            byte[] extradata = null;

            switch (format)
            {
                case AirPlay.Models.Enums.AudioFormat.AAC_ELD:
                    // RTP info: 96 mpeg4-generic/44100/2, mode=AAC-eld; constantDuration=480
                    // UxPlay-proven codec_data: f8e85000 (44100/2, spf 480)
                    codecId = AVCodecID.AV_CODEC_ID_AAC;
                    _frameLength = 480;
                    extradata = BuildAudioSpecificConfig(aot: 39, sampleRate: _sampleRate, channels: _channels);
                    break;
                case AirPlay.Models.Enums.AudioFormat.AAC:
                    // RTP info: 96 mpeg4-generic/44100/2, mode=AAC-main; constantDuration=1024
                    codecId = AVCodecID.AV_CODEC_ID_AAC;
                    _frameLength = 1024;
                    extradata = BuildAudioSpecificConfig(aot: 1, sampleRate: _sampleRate, channels: _channels);
                    break;
                case AirPlay.Models.Enums.AudioFormat.ALAC:
                    codecId = AVCodecID.AV_CODEC_ID_ALAC;
                    _frameLength = 352;
                    extradata = BuildAlacCookie(_frameLength, _channels, _bitDepth, _sampleRate);
                    break;
                default:
                    throw new NotSupportedException($"Audio format {format} is not supported by FFmpegAudioDecoder.");
            }

            var codec = ffmpeg.avcodec_find_decoder(codecId);
            if (codec == null)
            {
                throw new InvalidOperationException($"Decoder for codec {codecId} not found.");
            }

            _ctx = ffmpeg.avcodec_alloc_context3(codec);
            if (extradata != null)
            {
                _ctx->extradata_size = extradata.Length;
                _ctx->extradata = (byte*)ffmpeg.av_mallocz((ulong)(extradata.Length + ffmpeg.AV_INPUT_BUFFER_PADDING_SIZE));
                Marshal.Copy(extradata, 0, (IntPtr)_ctx->extradata, extradata.Length);
            }
            _ctx->request_sample_fmt = AVSampleFormat.AV_SAMPLE_FMT_S16;

            // Critical for AAC-ELD: the ELD+SBR config leaves avctx->sample_rate
            // at 0, which makes every decoded frame fail FFmpeg's output-frame
            // validity check ("An invalid frame was output by a decoder").
            // Presetting the rate fixes it (verified offline against real frames).
            _ctx->sample_rate = _sampleRate;
            _ctx->time_base.num = 1;
            _ctx->time_base.den = _sampleRate;

            if (ffmpeg.avcodec_open2(_ctx, codec, null) < 0)
            {
                throw new InvalidOperationException($"Failed to open decoder for {format}.");
            }

            _frame = ffmpeg.av_frame_alloc();
            _packet = ffmpeg.av_packet_alloc();
        }

        public AirPlay.Models.Enums.AudioFormat Type => _format;

        public int GetOutputStreamLength() => _frameLength * _channels * _bitDepth / 8;

        public int Config(int sampleRate, int channels, int bitDepth, int frameLength) => 0;

        public int DecodeFrame(byte[] input, ref byte[] output, int length)
        {
            DumpFrame(input);

            if (ffmpeg.av_new_packet(_packet, input.Length) < 0)
            {
                return -1;
            }
            fixed (byte* pSrc = input)
            {
                Buffer.MemoryCopy(pSrc, _packet->data, input.Length, input.Length);
            }

            if (ffmpeg.avcodec_send_packet(_ctx, _packet) < 0)
            {
                ffmpeg.av_packet_unref(_packet);
                return -1;
            }
            ffmpeg.av_packet_unref(_packet);

            var ret = ffmpeg.avcodec_receive_frame(_ctx, _frame);
            if (_dumpCount <= 30)
            {
                Console.WriteLine($"[audio] receive_frame ret={ret} ({StrError(ret)})");
            }
            if (ret != 0)
            {
                return -1;
            }

            // The FFmpeg AAC decoder always outputs FLTP (planar float); ALAC
            // outputs S16P or S16 depending on build. Convert everything to
            // interleaved s16le for playback.
            var channels = _frame->ch_layout.nb_channels;
            var outLen = _frame->nb_samples * channels * 2;
            if (output == null || output.Length < outLen)
            {
                output = new byte[outLen];
            }

            var isPlanar = ffmpeg.av_sample_fmt_is_planar(_ctx->sample_fmt) == 1;

            if (_ctx->sample_fmt == AVSampleFormat.AV_SAMPLE_FMT_S16)
            {
                Marshal.Copy((IntPtr)_frame->data[0], output, 0, outLen);
            }
            else if (isPlanar && _ctx->sample_fmt == AVSampleFormat.AV_SAMPLE_FMT_S16P)
            {
                for (var s = 0; s < _frame->nb_samples; s++)
                {
                    for (var c = 0; c < channels; c++)
                    {
                        var sample = ((short*)_frame->data[(uint)c])[s];
                        var offset = (s * channels + c) * 2;
                        output[offset] = (byte)(sample & 0xff);
                        output[offset + 1] = (byte)((sample >> 8) & 0xff);
                    }
                }
            }
            else if (isPlanar) // FLTP: planar float -> interleaved s16
            {
                const float scale = 32767f;
                for (var s = 0; s < _frame->nb_samples; s++)
                {
                    for (var c = 0; c < channels; c++)
                    {
                        var f = ((float*)_frame->data[(uint)c])[s];
                        var v = (short)Math.Clamp(f * scale, short.MinValue, short.MaxValue);
                        var offset = (s * channels + c) * 2;
                        output[offset] = (byte)(v & 0xff);
                        output[offset + 1] = (byte)((v >> 8) & 0xff);
                    }
                }
            }
            else
            {
                return -1; // unexpected sample format
            }

            _frameLength = _frame->nb_samples;
            ffmpeg.av_frame_unref(_frame);
            return 0;
        }

        private void DumpFrame(byte[] input)
        {
            if (_dumpCount >= 500) return;
            try
            {
                File.WriteAllBytes(Path.Combine(DumpDir, $"frame_{_dumpCount:D4}.bin"), input);
                _dumpCount++;
                if (_dumpCount == 1)
                {
                    File.WriteAllBytes(Path.Combine(DumpDir, "extradata.bin"), ToManagedBytes(_ctx->extradata, _ctx->extradata_size));
                }
            }
            catch { }
        }

        private static unsafe byte[] ToManagedBytes(byte* ptr, int size)
        {
            var data = new byte[size];
            Marshal.Copy((IntPtr)ptr, data, 0, size);
            return data;
        }

        private static string StrError(int code)
        {
            var buf = stackalloc byte[256];
            ffmpeg.av_strerror(code, buf, 256);
            return Marshal.PtrToStringAnsi((IntPtr)buf);
        }

        /// <summary>
        /// Build an MPEG-4 AudioSpecificConfig (ASC) bitstream.
        /// For AAC-ELD this reproduces UxPlay's proven codec_data f8e85000:
        /// escape AOT 39, freq index 4, channel config 2, then the ELD
        /// specific config bits (sbr=1 + zero padding).
        /// </summary>
        private static byte[] BuildAudioSpecificConfig(int aot, int sampleRate, int channels)
        {
            var freqIndex = GetFrequencyIndex(sampleRate);
            if (freqIndex < 0)
            {
                throw new NotSupportedException($"Sample rate {sampleRate} not supported.");
            }

            var writer = new BitWriter(8);

            if (aot > 31)
            {
                writer.Write(31, 5);              // escape marker
                writer.Write(aot - 32, 6);        // extended AOT
            }
            else
            {
                writer.Write(aot, 5);
            }

            writer.Write(freqIndex, 4);
            writer.Write(channels, 4);

            if (aot == 39) // AOT_ER_AAC_ELD -> ELD specific config
            {
                writer.Write(1, 1);               // eldSbrFlag
                writer.Write(0, 3);               // eldSamplingFreqIndex (bits used)
                writer.Write(0, 8);               // remaining zero padding
            }

            return writer.ToBytes();
        }

        /// <summary>
        /// Build the 36-byte ALAC QuickTime atom expected as extradata by the
        /// FFmpeg ALAC decoder:
        /// [0..3] atom size (36) / [4..7] "alac" / [8..11] version 0 /
        /// [12..15] samples per frame / [16] compat version / [17] sample size /
        /// [18] history mult (40) / [19] initial history (10) / [20] rice limit (14) /
        /// [21] channels / [22..23] maxRun (255) / [24..27] max frame size /
        /// [28..31] avg bitrate / [32..35] sample rate.
        /// </summary>
        private static byte[] BuildAlacCookie(int frameLength, int channels, int bitDepth, int sampleRate)
        {
            var cookie = new byte[36];
            void PutBE(int offset, int value, int size)
            {
                for (var i = 0; i < size; i++)
                {
                    cookie[offset + i] = (byte)((value >> (8 * (size - 1 - i))) & 0xff);
                }
            }

            PutBE(0, 36, 4);               // atom size
            PutBE(4, 0x616C6163, 4);       // tag "alac"
            PutBE(8, 0, 4);                // tag version
            PutBE(12, frameLength, 4);     // samples per frame
            cookie[16] = 0;                // compatible version
            cookie[17] = (byte)bitDepth;   // sample size
            cookie[18] = 40;               // history mult
            cookie[19] = 10;               // initial history
            cookie[20] = 14;               // rice param limit
            cookie[21] = (byte)channels;   // channels
            PutBE(22, 255, 2);             // max run
            PutBE(24, 0, 4);               // max coded frame size
            PutBE(28, 0, 4);               // average bitrate
            PutBE(32, sampleRate, 4);      // sample rate
            return cookie;
        }

        private static int GetFrequencyIndex(int sampleRate) => sampleRate switch
        {
            96000 => 0,
            88200 => 1,
            64000 => 2,
            48000 => 3,
            44100 => 4,
            32000 => 5,
            24000 => 6,
            22050 => 7,
            16000 => 8,
            12000 => 9,
            11025 => 10,
            8000 => 11,
            _ => -1,
        };

        public void Dispose()
        {
            var frame = _frame;
            ffmpeg.av_frame_free(&frame);
            var packet = _packet;
            ffmpeg.av_packet_free(&packet);
            var ctx = _ctx;
            ffmpeg.avcodec_free_context(&ctx);
        }
    }

    /// <summary>MSB-first bit writer for building MPEG-4 config structures.</summary>
    internal ref struct BitWriter
    {
        private byte[] _data;
        private int _bitPosition;

        public BitWriter(int capacity)
        {
            _data = new byte[capacity];
            _bitPosition = 0;
        }

        public void Write(int value, int bitCount)
        {
            for (var i = bitCount - 1; i >= 0; i--)
            {
                var bit = (value >> i) & 1;
                var byteIndex = _bitPosition >> 3;
                if (bit == 1)
                {
                    _data[byteIndex] |= (byte)(0x80 >> (_bitPosition & 7));
                }
                _bitPosition++;
            }
        }

        public byte[] ToBytes() => _data;
    }
}

