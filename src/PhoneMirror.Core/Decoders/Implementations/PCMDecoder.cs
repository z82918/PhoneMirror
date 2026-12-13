using System;
using AirPlay.Models.Enums;

namespace AirPlay
{
    /// <summary>
    /// Passthrough fallback decoder (raw data as-is). Used when no real
    /// decoder could be initialized for the negotiated audio format.
    /// </summary>
    public class PCMDecoder : IDecoder
    {
        public AudioFormat Type => AudioFormat.PCM;

        public int Config(int sampleRate, int channels, int bitDepth, int frameLength)
        {
            return 0;
        }

        public int DecodeFrame(byte[] input, ref byte[] output, int length)
        {
            if (output == null || output.Length < input.Length)
            {
                output = new byte[input.Length];
            }
            var copy = Math.Min(input.Length, output.Length);
            Array.Copy(input, 0, output, 0, copy);
            return 0;
        }

        public int GetOutputStreamLength()
        {
            // Upper bound of one RAOP packet payload; DecodeFrame reallocates
            // the output buffer as needed.
            return 50000;
        }
    }
}
