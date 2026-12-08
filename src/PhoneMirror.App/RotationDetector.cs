using System;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Threading;
using System.Threading.Tasks;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;

namespace PhoneMirror.App
{
    /// <summary>
    /// Detects the orientation of fullscreen rotated video content inside a
    /// portrait mirror stream: samples one frame per second, runs the built-in
    /// Windows OCR at four rotations (0/90/180/270), and votes on which
    /// direction yields the most readable text. Emits a result only after the
    /// same direction wins several consecutive samples (debounce).
    /// </summary>
    public sealed class RotationDetector : IDisposable
    {
        // Downscaled OCR input width (keeps each OCR pass ~10-20ms)
        private const int SampleWidth = 540;
        // Minimum characters for a confident winner
        private const int MinChars = 4;
        // Winner must beat the runner-up by this factor
        private const double MarginFactor = 1.8;
        // Consecutive wins needed before the result is emitted
        private const int RequiredVotes = 3;

        private readonly OcrEngine _ocr;
        private readonly Timer _timer;
        private readonly Action<int> _onDetected;

        private readonly object _frameLock = new();
        private byte[] _framePixels;
        private int _frameW, _frameH;

        private bool _busy;
        private int _candidate = -1;
        private int _candidateVotes;

        /// <summary>True when a usable Windows OCR engine exists.</summary>
        public bool IsAvailable { get; }

        public RotationDetector(Action<int> onDetected)
        {
            _onDetected = onDetected ?? throw new ArgumentNullException(nameof(onDetected));

            OcrEngine engine = null;
            try
            {
                engine = OcrEngine.TryCreateFromUserProfileLanguages();
                if (engine == null)
                {
                    foreach (var tag in new[] { "zh-CN", "en-US", "ja-JP", "ko-KR" })
                    {
                        try
                        {
                            engine = OcrEngine.TryCreateFromLanguage(new Language(tag));
                            if (engine != null) break;
                        }
                        catch { }
                    }
                }
            }
            catch
            {
                engine = null;
            }

            IsAvailable = engine != null;
            _ocr = engine;

            if (IsAvailable)
            {
                Console.WriteLine($"[rotation] OCR engine ready ({_ocr.RecognizerLanguage.LanguageTag})");
                _timer = new Timer(_ => _ = SampleAsync(), null, 2500, 1000);
            }
            else
            {
                Console.WriteLine("[rotation] no OCR engine available - auto rotation disabled");
            }
        }

        /// <summary>
        /// Feed the latest decoded BGRA frame (safe to call every frame; only
        /// the most recent one is kept for sampling).
        /// </summary>
        public void Submit(byte[] bgra, int width, int height)
        {
            if (!IsAvailable || bgra == null) return;
            lock (_frameLock)
            {
                _framePixels = bgra;
                _frameW = width;
                _frameH = height;
            }
        }

        private async Task SampleAsync()
        {
            if (_busy) return;
            _busy = true;
            try
            {
                byte[] pixels;
                int w, h;
                lock (_frameLock)
                {
                    if (_framePixels == null) return;
                    pixels = _framePixels;
                    w = _frameW;
                    h = _frameH;
                }

                // Auto rotation only makes sense for portrait streams; landscape
                // streams already carry the orientation in their dimensions.
                if (w >= h) return;

                var (small, sw, sh) = Downscale(pixels, w, h, SampleWidth);

                var scores = new double[4];
                for (var angle = 0; angle < 360; angle += 90)
                {
                    scores[angle / 90] = await ScoreAsync(small, sw, sh, angle);
                }

                var best = 0;
                for (var i = 1; i < 4; i++)
                {
                    if (scores[i] > scores[best]) best = i;
                }

                var second = -1;
                for (var i = 0; i < 4; i++)
                {
                    if (i != best && (second < 0 || scores[i] > scores[second])) second = i;
                }

                var bestScore = scores[best];
                var secondScore = second < 0 ? 0 : scores[second];

                if (bestScore < MinChars || bestScore < secondScore * MarginFactor)
                {
                    return; // not confident - keep current orientation
                }

                if (best * 90 == _candidate)
                {
                    _candidateVotes++;
                }
                else
                {
                    _candidate = best * 90;
                    _candidateVotes = 1;
                }

                if (_candidateVotes >= RequiredVotes)
                {
                    _onDetected(_candidate);
                }
            }
            catch (Exception ex)
            {
                Console.WriteLine($"[rotation] sample failed: {ex.Message}");
            }
            finally
            {
                _busy = false;
            }
        }

        /// <summary>OCR one rotated variant and score by recognized text length.</summary>
        private async Task<double> ScoreAsync(byte[] bgra, int width, int height, int angle)
        {
            var rotated = RotatePixels(bgra, width, height, angle);
            var rw = angle == 90 || angle == 270 ? height : width;
            var rh = angle == 90 || angle == 270 ? width : height;

            SoftwareBitmap bitmap = null;
            try
            {
                bitmap = SoftwareBitmap.CreateCopyFromBuffer(
                    rotated.AsBuffer(), BitmapPixelFormat.Bgra8, rw, rh, BitmapAlphaMode.Ignore);

                var result = await _ocr.RecognizeAsync(bitmap).AsTask();
                var text = result?.Text ?? string.Empty;

                var chars = 0;
                foreach (var c in text)
                {
                    if (!char.IsWhiteSpace(c)) chars++;
                }
                return chars;
            }
            finally
            {
                bitmap?.Dispose();
            }
        }

        /// <summary>Simple nearest-neighbor downscale to the target width.</summary>
        private static (byte[] Pixels, int Width, int Height) Downscale(byte[] src, int w, int h, int targetWidth)
        {
            var scale = (double)targetWidth / w;
            var dw = targetWidth;
            var dh = Math.Max(1, (int)Math.Round(h * scale));

            var dst = new byte[dw * dh * 4];
            for (var y = 0; y < dh; y++)
            {
                var sy = Math.Min(h - 1, (int)(y / scale));
                var srcRow = sy * w * 4;
                var dstRow = y * dw * 4;
                for (var x = 0; x < dw; x++)
                {
                    var sx = Math.Min(w - 1, (int)(x / scale));
                    var si = srcRow + sx * 4;
                    var di = dstRow + x * 4;
                    dst[di] = src[si];
                    dst[di + 1] = src[si + 1];
                    dst[di + 2] = src[si + 2];
                    dst[di + 3] = src[si + 3];
                }
            }
            return (dst, dw, dh);
        }

        /// <summary>Rotate a BGRA pixel buffer by multiples of 90 degrees.</summary>
        private static byte[] RotatePixels(byte[] src, int w, int h, int angle)
        {
            switch (angle)
            {
                case 0:
                    return (byte[])src.Clone();
                case 180:
                    {
                        var dst = new byte[src.Length];
                        for (var y = 0; y < h; y++)
                        {
                            var dy = h - 1 - y;
                            Array.Copy(src, y * w * 4, dst, dy * w * 4, w * 4);
                            // reverse pixel order within the row
                            for (var x = 0; x < w / 2; x++)
                            {
                                SwapPixel(dst, dy * w + x, dy * w + (w - 1 - x));
                            }
                        }
                        return dst;
                    }
                case 90: // clockwise: dst(x', y') = src(y, h-1-x)
                    {
                        var dw = h;
                        var dh = w;
                        var dst = new byte[dw * dh * 4];
                        for (var y = 0; y < h; y++)
                        {
                            for (var x = 0; x < w; x++)
                            {
                                var dx = h - 1 - y;
                                var dy = x;
                                CopyPixel(src, (y * w + x) * 4, dst, (dy * dw + dx) * 4);
                            }
                        }
                        return dst;
                    }
                case 270: // counter-clockwise: dst(x', y') = src(w-1-y, x)
                    {
                        var dw = h;
                        var dh = w;
                        var dst = new byte[dw * dh * 4];
                        for (var y = 0; y < h; y++)
                        {
                            for (var x = 0; x < w; x++)
                            {
                                var dx = y;
                                var dy = w - 1 - x;
                                CopyPixel(src, (y * w + x) * 4, dst, (dy * dw + dx) * 4);
                            }
                        }
                        return dst;
                    }
                default:
                    throw new ArgumentException("angle must be a multiple of 90", nameof(angle));
            }
        }

        private static void CopyPixel(byte[] src, int si, byte[] dst, int di)
        {
            dst[di] = src[si];
            dst[di + 1] = src[si + 1];
            dst[di + 2] = src[si + 2];
            dst[di + 3] = src[si + 3];
        }

        private static void SwapPixel(byte[] buf, int a, int b)
        {
            for (var i = 0; i < 4; i++)
            {
                (buf[a * 4 + i], buf[b * 4 + i]) = (buf[b * 4 + i], buf[a * 4 + i]);
            }
        }

        public void Dispose()
        {
            _timer?.Dispose();
        }
    }
}
