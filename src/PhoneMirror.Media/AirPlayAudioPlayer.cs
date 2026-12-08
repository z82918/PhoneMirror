using System;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace PhoneMirror.Media
{
    /// <summary>
    /// Plays decoded RAOP PCM audio (44.1kHz, stereo, s16le) via Windows WASAPI.
    /// </summary>
    public sealed class AirPlayAudioPlayer : IDisposable
    {
        private readonly BufferedWaveProvider _buffer;
        private readonly WasapiOut _output;

        public AirPlayAudioPlayer()
        {
            var waveFormat = new WaveFormat(44100, 16, 2);
            _buffer = new BufferedWaveProvider(waveFormat)
            {
                BufferDuration = TimeSpan.FromMilliseconds(400),
                DiscardOnBufferOverflow = true,
            };

            _output = new WasapiOut(AudioClientShareMode.Shared, 50);
            _output.Init(_buffer);
            _output.Play();
        }

        /// <summary>Maximum tolerated playback latency. Audio buffering above
        /// this threshold is dropped so the stream resyncs after interruptions
        /// (e.g. video/app switches on the phone).</summary>
        private static readonly TimeSpan MaxLatency = TimeSpan.FromMilliseconds(150);

        /// <summary>Queue decoded PCM bytes for playback.</summary>
        public void Play(byte[] pcm)
        {
            if (pcm == null || pcm.Length == 0) return;

            try
            {
                if (_buffer.BufferedDuration > MaxLatency)
                {
                    _buffer.ClearBuffer();
                }
            }
            catch
            {
                // buffer is being consumed concurrently; next Play() retries
            }

            _buffer.AddSamples(pcm, 0, pcm.Length);
        }

        public void Flush() => _buffer.ClearBuffer();

        public void Dispose()
        {
            _output?.Dispose();
        }
    }
}
