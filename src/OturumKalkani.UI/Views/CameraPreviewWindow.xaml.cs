using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.UI.ViewModels;

namespace OturumKalkani.UI.Views;

/// <summary>
/// Canlı kamera önizleme penceresi ("Kamerayı Test Et").
/// <see cref="CameraCaptureService.PreviewAsync"/> ile kareleri alır ve ayrıca tek karelik
/// fotoğraf çekip kayıt klasörüne yazabilir.
/// </summary>
public partial class CameraPreviewWindow : Window
{
    private readonly CameraPreviewViewModel _viewModel;

    public CameraPreviewWindow(ICameraCaptureService camera, FileLogger logger, CameraSettings cameraSettings, string captureDirectory)
    {
        InitializeComponent();
        _viewModel = new CameraPreviewViewModel(camera, logger, cameraSettings, captureDirectory, Close);
        DataContext = _viewModel;

        Loaded += async (_, _) => await _viewModel.StartAsync();
        Closed += (_, _) => _viewModel.Stop();
    }

    /// <summary>Önizleme penceresinin görünüm modeli.</summary>
    public sealed class CameraPreviewViewModel : ObservableObject
    {
        private readonly ICameraCaptureService _camera;
        private readonly FileLogger _logger;
        private readonly CameraSettings _settings;
        private readonly string _captureDirectory;
        private readonly Action _close;
        private CancellationTokenSource? _cts;
        private BitmapImage? _frame;
        private bool _hasFrame;
        private string _statusMessage = "Kamera açılıyor…";
        private string _fpsText = "-";
        private long _lastTicks;
        private int _frameCount;

        public CameraPreviewViewModel(ICameraCaptureService camera, FileLogger logger, CameraSettings settings, string captureDirectory, Action close)
        {
            _camera = camera;
            _logger = logger;
            _settings = settings;
            _captureDirectory = captureDirectory;
            _close = close;

            SnapshotCommand = new AsyncRelayCommand(SnapshotAsync);
            CloseCommand = new RelayCommand(close);
        }

        public AsyncRelayCommand SnapshotCommand { get; }
        public RelayCommand CloseCommand { get; }

        public string CameraName => $"Kamera {_settings.DeviceIndex}";
        public string WarmupText => $"{_settings.WarmupMs} ms";

        public BitmapImage? Frame
        {
            get => _frame;
            private set => SetProperty(ref _frame, value);
        }

        public bool HasFrame
        {
            get => _hasFrame;
            private set => SetProperty(ref _hasFrame, value);
        }

        public string StatusMessage
        {
            get => _statusMessage;
            private set => SetProperty(ref _statusMessage, value);
        }

        public string FpsText
        {
            get => _fpsText;
            private set => SetProperty(ref _fpsText, value);
        }

        public async Task StartAsync()
        {
            _cts?.Cancel();
            _cts = new CancellationTokenSource();
            var token = _cts.Token;
            StatusMessage = "Kamera açılıyor, ısınma süresi bekleniyor…";

            try
            {
                await _camera.PreviewAsync(_settings, jpeg => DispatchFrame(jpeg), token);
            }
            catch (OperationCanceledException)
            {
                // Pencere kapatıldı.
            }
            catch (Exception ex)
            {
                _logger.Warn($"Kamera önizlemesi başlatılamadı: {ex.Message}");
                StatusMessage = ex.Message;
            }
        }

        public void Stop()
        {
            try
            {
                _cts?.Cancel();
                _cts?.Dispose();
                _cts = null;
            }
            catch
            {
                // Yoksay.
            }
        }

        private void DispatchFrame(byte[] jpeg)
        {
            var dispatcher = Application.Current?.Dispatcher;
            if (dispatcher is null)
            {
                return;
            }

            dispatcher.BeginInvoke(new Action(() =>
            {
                try
                {
                    using var stream = new MemoryStream(jpeg);
                    var image = new BitmapImage();
                    image.BeginInit();
                    image.CacheOption = BitmapCacheOption.OnLoad;
                    image.StreamSource = stream;
                    image.EndInit();
                    image.Freeze();

                    Frame = image;
                    HasFrame = true;
                    StatusMessage = "Canlı görüntü akıyor. Fotoğraf çekmek için \"Fotoğraf Çek\"e basın.";

                    _frameCount++;
                    var now = Stopwatch.GetTimestamp();
                    if (_lastTicks == 0)
                    {
                        _lastTicks = now;
                        _frameCount = 0;
                    }
                    else
                    {
                        var seconds = (now - _lastTicks) / (double)Stopwatch.Frequency;
                        if (seconds >= 1)
                        {
                            FpsText = $"{_frameCount / seconds:0} fps";
                            _frameCount = 0;
                            _lastTicks = now;
                        }
                    }
                }
                catch
                {
                    // Bozuk kare: sessizce atla.
                }
            }));
        }

        private async Task SnapshotAsync()
        {
            StatusMessage = "Fotoğraf çekiliyor…";

            // Önizleme kamerayı tuttuğu için önce onu durdur, sonra tek karelik çekim yap.
            Stop();
            await Task.Delay(400);

            var result = await _camera.CaptureAsync(_settings, _captureDirectory);
            if (result.Success)
            {
                StatusMessage = $"Fotoğraf kaydedildi: {result.FilePath}";
            }
            else
            {
                StatusMessage = $"Çekilemedi: {result.Error}";
            }

            // Önizlemeyi yeniden başlat.
            await StartAsync();
        }
    }
}
