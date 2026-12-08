using System;
using System.Collections.Concurrent;
using System.Threading;
using System.Threading.Tasks;
using AirPlay;
using AirPlay.Listeners;
using AirPlay.Models;
using AirPlay.Models.Enums;
using PhoneMirror.Media;

namespace PhoneMirror.App
{
    /// <summary>
    /// Hosts the AirPlay receiver and bridges its events to the UI
    /// (video rendering) and the audio player.
    /// </summary>
    public sealed class AirPlayHost : IDisposable
    {
        private readonly AirPlayReceiver _receiver;
        private readonly H264VideoDecoder _videoDecoder;
        private readonly AirPlayAudioPlayer _audioPlayer;
        private readonly ConcurrentQueue<H264Data> _frameQueue = new();
        private readonly CancellationTokenSource _cts = new();
        private Task _videoPumpTask;

        /// <summary>Decoded BGRA frame ready for display.</summary>
        public event Action<byte[], int, int> VideoFrameDecoded;

        /// <summary>iPhone connected / mirroring stream established.</summary>
        public event Action<string> StatusChanged;

        public string DeviceName { get; }

        public AirPlayHost(string deviceName)
        {
            DeviceName = deviceName;

            _videoDecoder = new H264VideoDecoder();
            _audioPlayer = new AirPlayAudioPlayer();

            _receiver = new AirPlayReceiver(deviceName, airTunesPort: 5000, airPlayPort: 7000);

            // Audio decoders come from the Media project (FFmpeg-backed)
            AudioListener.DecoderFactory = format => CreateAudioDecoder(format);

            _receiver.OnH264DataReceived += OnH264DataReceived;
            _receiver.OnPCMDataReceived += OnPcmDataReceived;
            _receiver.OnAudioFlushReceived += (_, __) => _audioPlayer.Flush();
        }

        public async Task StartAsync()
        {
            _videoPumpTask = Task.Run(() => VideoPumpAsync(_cts.Token));

            await _receiver.StartListeners(_cts.Token);
            await _receiver.StartMdnsAsync();

            StatusChanged?.Invoke($"等待 iPhone 连接（局域网内设备名：{DeviceName}）");
        }

        private static IDecoder CreateAudioDecoder(AudioFormat format)
        {
            try
            {
                var decoder = new FFmpegAudioDecoder(format);
                Console.WriteLine($"Audio decoder ready: {format} (frameLength {decoder.GetOutputStreamLength()} bytes)");
                return decoder;
            }
            catch (NotSupportedException)
            {
                return null; // falls back to PCM passthrough in Core
            }
            catch (Exception ex)
            {
                Console.WriteLine($"Audio decoder init failed for {format}: {ex.Message}");
                return null;
            }
        }

        private void OnH264DataReceived(object sender, H264Data e)
        {
            // Keep only a small backlog: decoding slower than the stream means
            // we should drop old frames instead of growing latency.
            while (_frameQueue.Count > 2 && _frameQueue.TryDequeue(out _))
            {
            }
            _frameQueue.Enqueue(e);
        }

        private long _pcmCount;

        private void OnPcmDataReceived(object sender, PcmData e)
        {
            try
            {
                _pcmCount++;
                if (_pcmCount == 1 || _pcmCount % 2000 == 0)
                {
                    Console.WriteLine($"PCM #{_pcmCount} len={e.Length} dataLen={e.Data?.Length ?? 0}");
                }

                var data = e.Data;
                var length = e.Data != null && e.Length > 0 && e.Length <= e.Data.Length ? e.Length : e.Data?.Length ?? 0;
                if (length > 0)
                {
                    if (length == data.Length)
                    {
                        _audioPlayer.Play(data);
                    }
                    else
                    {
                        var pcm = new byte[length];
                        Buffer.BlockCopy(data, 0, pcm, 0, length);
                        _audioPlayer.Play(pcm);
                    }
                }
            }
            catch
            {
                // never let audio errors kill the receive loop
            }
        }

        private async Task VideoPumpAsync(CancellationToken token)
        {
            while (!token.IsCancellationRequested)
            {
                if (_frameQueue.TryDequeue(out var frame))
                {
                    try
                    {
                        if (_videoDecoder.TryDecodeFrame(frame.Data, out var bgra, out var w, out var h))
                        {
                            VideoFrameDecoded?.Invoke(bgra, w, h);
                            if (StatusChanged != null && _frameQueue.Count >= 0)
                            {
                                StatusChanged?.Invoke($"正在镜像 {frame.Width}×{frame.Height}");
                            }
                        }
                    }
                    catch
                    {
                        // skip broken frames
                    }
                }
                else
                {
                    await Task.Delay(2, token).ConfigureAwait(false);
                }
            }
        }

        public void StopAudio() => _audioPlayer.Flush();

        public void Dispose()
        {
            _cts.Cancel();
            try { _videoPumpTask?.Wait(500); } catch { }
            _videoDecoder?.Dispose();
            _audioPlayer?.Dispose();
        }
    }
}
