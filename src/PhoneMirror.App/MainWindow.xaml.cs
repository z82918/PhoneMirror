using System;
using System.IO;
using System.Media;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using PhoneMirror.Media;

namespace PhoneMirror.App
{
    public partial class MainWindow : Window
    {
        private AirPlayHost _host;
        private WriteableBitmap _videoBitmap;
        private bool _isFullscreen;
        private WindowState _restoreState;
        private string _lastStatus;
        private int _rotation; // 0 / 90 / 180 / 270
        private int _videoW, _videoH;
        private bool _rotationAutoResetDone;
        private RotationDetector _rotDetector;
        private DateTime _lastManualRotate = DateTime.MinValue;

        private static string SettingsPath
        {
            get
            {
                var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "PhoneMirror");
                Directory.CreateDirectory(dir);
                return Path.Combine(dir, "settings.json");
            }
        }

        private int LoadRotation()
        {
            try
            {
                var json = File.ReadAllText(SettingsPath);
                return int.TryParse(System.Text.RegularExpressions.Regex.Match(json, "\"rotation\"\\s*:\\s*(\\d+)").Groups[1].Value, out var r) ? r : 0;
            }
            catch
            {
                return 0;
            }
        }

        private void SaveRotation(int rotation)
        {
            try
            {
                File.WriteAllText(SettingsPath, $"{{ \"rotation\": {rotation} }}");
            }
            catch { }
        }

        public MainWindow()
        {
            InitializeComponent();
            Loaded += OnLoaded;
            Closing += (_, __) =>
            {
                _host?.Dispose();
                _rotDetector?.Dispose();
            };
        }

        private async void OnLoaded(object sender, RoutedEventArgs e)
        {
            try
            {
                FFmpegLoader.Initialize();
                _host = new AirPlayHost(Environment.MachineName);
                _host.VideoFrameDecoded += OnVideoFrameDecoded;
                _host.StatusChanged += OnStatusChanged;

                // OCR-based orientation detection (portrait streams only)
                _rotDetector = new RotationDetector(OnAutoRotationDetected);
                _host.VideoFrameDecoded += (bgra, w, h) => _rotDetector.Submit(bgra, w, h);

                await _host.StartAsync();
            }
            catch (Exception ex)
            {
                OnStatusChanged($"启动失败: {ex.Message}");
            }
        }

        private void OnVideoFrameDecoded(byte[] bgra, int width, int height)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (_videoBitmap == null || _videoBitmap.PixelWidth != width || _videoBitmap.PixelHeight != height)
                {
                    var oldAspect = _videoBitmap == null ? 0 : (double)_videoBitmap.PixelWidth / _videoBitmap.PixelHeight;
                    _videoBitmap = new WriteableBitmap(width, height, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null);
                    VideoImage.Source = _videoBitmap;
                    _videoW = width;
                    _videoH = height;

                    // First frame: apply the remembered rotation (user set it once)
                    if (oldAspect == 0)
                    {
                        ApplyRotation(LoadRotation());
                    }

                    // Phone rotated (portrait <-> landscape): re-fit the window
                    // to the new video aspect ratio.
                    var newAspect = (double)width / height;
                    if (oldAspect != 0 && Math.Abs(newAspect - oldAspect) > 0.15)
                    {
                        // Native orientation change: content is upright again,
                        // so the remembered manual rotation no longer applies.
                        if (!_rotationAutoResetDone)
                        {
                            _rotationAutoResetDone = true;
                            ApplyRotation(0);
                            SaveRotation(0);
                        }
                        AdaptWindowToVideo(newAspect);
                    }
                }
                _videoBitmap.WritePixels(new Int32Rect(0, 0, width, height), bgra, width * 4, 0);

                if (VideoImage.Visibility != Visibility.Visible)
                {
                    VideoImage.Visibility = Visibility.Visible;
                    Placeholder.Visibility = Visibility.Collapsed;
                }
            });
        }

        private void AdaptWindowToVideo(double aspect)
        {
            if (_isFullscreen || WindowState != WindowState.Normal)
            {
                return; // maximized/fullscreen already fills via Stretch=Uniform
            }

            var workArea = SystemParameters.WorkArea;
            var maxW = workArea.Width - 24;
            var maxH = workArea.Height - 60; // leave room for taskbar + chrome bar

            // Keep the current height, derive width from the new aspect ratio
            var targetH = Math.Min(ActualHeight, maxH);
            var targetW = targetH * aspect;

            if (targetW > maxW)
            {
                targetW = maxW;
                targetH = targetW / aspect;
            }

            targetW = Math.Max(targetW, MinWidth);
            targetH = Math.Max(targetH, MinHeight);

            // Keep the window centered on its previous position
            var centerX = Left + ActualWidth / 2;
            var centerY = Top + ActualHeight / 2;

            Width = targetW;
            Height = targetH;
            Left = Math.Max(workArea.Left, centerX - targetW / 2);
            Top = Math.Max(workArea.Top, centerY - targetH / 2);
        }

        private void OnStatusChanged(string status)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (status == _lastStatus) return;
                _lastStatus = status;
                StatusText.Text = status;
                if (status.StartsWith("等待") || status.StartsWith("启动失败"))
                {
                    VideoImage.Visibility = Visibility.Collapsed;
                    Placeholder.Visibility = Visibility.Visible;
                }
            });
        }

        private void ChromeBar_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleMaximize();
            }
            else if (e.ButtonState == MouseButtonState.Pressed)
            {
                try { DragMove(); } catch { }
            }
        }

        private void VideoArea_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2)
            {
                ToggleFullscreen();
            }
        }

        private void BtnMinimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
        private void BtnMaximize_Click(object sender, RoutedEventArgs e) => ToggleMaximize();
        private void BtnClose_Click(object sender, RoutedEventArgs e) => Close();

        private void ToggleMaximize()
        {
            WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;
        }

        private void BtnFullscreen_Click(object sender, RoutedEventArgs e) => ToggleFullscreen();

        private void BtnRotate_Click(object sender, RoutedEventArgs e)
        {
            _lastManualRotate = DateTime.UtcNow; // pause auto-detection for a while
            ApplyRotation((_rotation + 90) % 360);
            SaveRotation(_rotation);

            // Re-fit the window to the rotated aspect ratio
            if (_videoW > 0 && !_isFullscreen && WindowState == WindowState.Normal)
            {
                var aspect = _rotation == 90 || _rotation == 270
                    ? (double)_videoH / _videoW
                    : (double)_videoW / _videoH;
                AdaptWindowToVideo(aspect);
            }
        }

        private void ApplyRotation(int rotation)
        {
            _rotation = ((rotation % 360) + 360) % 360;
            VideoImage.LayoutTransform = _rotation == 0 ? null : new System.Windows.Media.RotateTransform(_rotation);
        }

        /// <summary>Applies a confident OCR-detected orientation (UI thread).</summary>
        private void OnAutoRotationDetected(int angle)
        {
            Dispatcher.BeginInvoke(() =>
            {
                // Manual choice made recently wins over the detector
                if ((DateTime.UtcNow - _lastManualRotate).TotalSeconds < 30) return;
                if (angle == _rotation) return;

                ApplyRotation(angle);

                if (_videoW > 0 && !_isFullscreen && WindowState == WindowState.Normal)
                {
                    var aspect = angle == 90 || angle == 270
                        ? (double)_videoH / _videoW
                        : (double)_videoW / _videoH;
                    AdaptWindowToVideo(aspect);
                }
            });
        }

        private void ToggleFullscreen()
        {
            _isFullscreen = !_isFullscreen;
            if (_isFullscreen)
            {
                _restoreState = WindowState;
                ChromeBar.Visibility = Visibility.Collapsed;
                WindowState = WindowState.Maximized;
                BtnFullscreen.Content = "退出全屏";
            }
            else
            {
                ChromeBar.Visibility = Visibility.Visible;
                WindowState = _restoreState;
                BtnFullscreen.Content = "全屏";
            }
        }

        protected override void OnPreviewKeyDown(KeyEventArgs e)
        {
            if (e.Key == Key.R)
            {
                BtnRotate_Click(this, e);
                e.Handled = true;
            }
            else if (e.Key == Key.Escape && _isFullscreen)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            else if (e.Key == Key.F11)
            {
                ToggleFullscreen();
                e.Handled = true;
            }
            base.OnPreviewKeyDown(e);
        }

        private void BtnScreenshot_Click(object sender, RoutedEventArgs e)
        {
            if (VideoImage.Source is not BitmapSource source)
            {
                return;
            }

            var dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "PhoneMirror");
            Directory.CreateDirectory(dir);
            var file = Path.Combine(dir, $"phone-mirror-{DateTime.Now:yyyyMMdd-HHmmss}.png");

            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(source));
            using (var fs = File.Create(file))
            {
                encoder.Save(fs);
            }

            OnStatusChanged($"截图已保存: {Path.GetFileName(file)}");
            SystemSounds.Exclamation.Play();
        }
    }
}
