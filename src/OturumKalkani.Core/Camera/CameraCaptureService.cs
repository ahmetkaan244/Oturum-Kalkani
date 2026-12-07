using System.Diagnostics;
using OpenCvSharp;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;

namespace OturumKalkani.Core.Camera;

/// <summary>Kamera önizlemesinden gelen kare.</summary>
public sealed class FrameEventArgs(byte[] jpegBytes, long frameNumber) : EventArgs
{
    public byte[] JpegBytes { get; } = jpegBytes;
    public long FrameNumber { get; } = frameNumber;
}

/// <summary>
/// Kameradan fotoğraf çeken ortak servis.
/// <para>
/// Kamera açılır, <c>WarmupMs</c> kadar beklenir (otomatik pozlama/odak otursun diye), birkaç kare
/// atılır ve son geçerli kare JPEG olarak diske yazılır. Her durumda kaynak <c>Dispose</c> ile bırakılır.
/// </para>
/// </summary>
public sealed class CameraCaptureService : ICameraCaptureService, IDisposable
{
    private readonly FileLogger _logger;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly object _frameLock = new();
    private bool _disposed;

    public CameraCaptureService(FileLogger logger)
    {
        _logger = logger;
    }

    /// <summary>Önizleme sırasında çekilen kare (JPEG).</summary>
    public event EventHandler<FrameEventArgs>? FrameAvailable;

    /// <summary>Fotoğrafı çeker ve kaydeder.</summary>
    public async Task<CaptureResult> CaptureAsync(CameraSettings camera, string outputDirectory, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(camera);
        var stopwatch = Stopwatch.StartNew();

        if (string.IsNullOrWhiteSpace(outputDirectory))
        {
            outputDirectory = AppConstants.DefaultCaptureDirectory;
        }

        // Aynı anda iki çekim yapılmasın: kamera tek kaynaktır.
        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(20), cancellationToken).ConfigureAwait(false))
        {
            return CaptureResult.Failed("Kamera meşgul: başka bir çekim sürüyor.", stopwatch.Elapsed);
        }

        try
        {
            return await Task.Run(() => CaptureCore(camera, outputDirectory, stopwatch), cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            return CaptureResult.Failed("Çekim iptal edildi.", stopwatch.Elapsed);
        }
        catch (Exception ex)
        {
            _logger.Error("Kameradan fotoğraf çekilirken beklenmeyen hata.", ex);
            return CaptureResult.Failed(ex.Message, stopwatch.Elapsed);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Canlı önizleme döngüsü. <paramref name="onFrame"/> her karede çağrılır; iptal edilene kadar sürer.
    /// </summary>
    public async Task PreviewAsync(CameraSettings camera, Action<byte[]> onFrame, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(onFrame);

        if (!await _gate.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidOperationException("Kamera meşgul. Lütfen diğer çekimin bitmesini bekleyin.");
        }

        try
        {
            await Task.Run(() => PreviewCore(camera, onFrame, cancellationToken), cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    private CaptureResult CaptureCore(CameraSettings camera, string outputDirectory, Stopwatch stopwatch)
    {
        Directory.CreateDirectory(outputDirectory);

        using var capture = OpenCamera(camera.DeviceIndex);
        if (!capture.IsOpened())
        {
            var message = $"Kamera {camera.DeviceIndex} açılamadı. Cihaz bağlı mı, başka bir uygulama kullanıyor mu?";
            _logger.Warn(message);
            return CaptureResult.Failed(message, stopwatch.Elapsed);
        }

        WarmUp(camera, stopwatch);

        using var frame = new Mat();
        Mat? last = null;
        try
        {
            // Birkaç kare atıp en tazeyi alalım; bazı sürücüler ilk karede siyah görüntü verir.
            for (var i = 0; i < 5; i++)
            {
                if (!capture.Read(frame) || frame.Empty())
                {
                    Thread.Sleep(120);
                    continue;
                }

                last?.Dispose();
                last = frame.Clone();
            }

            if (last is null)
            {
                _logger.Warn("Kamera açıldı ama kare okunamadı.");
                return CaptureResult.Failed("Kameradan görüntü alınamadı.", stopwatch.Elapsed);
            }

            using (last)
            using (var prepared = PrepareImage(last, camera))
            {
                var path = BuildFilePath(outputDirectory);
                var parameters = new[]
                {
                    new ImageEncodingParam(ImwriteFlags.JpegQuality, Math.Clamp(camera.JpegQuality, 1, 100))
                };

                if (!Cv2.ImWrite(path, prepared, parameters))
                {
                    return CaptureResult.Failed("Fotoğraf diske yazılamadı.", stopwatch.Elapsed);
                }

                stopwatch.Stop();
                _logger.Info($"Fotoğraf kaydedildi: {path} ({stopwatch.ElapsedMilliseconds} ms)");
                return CaptureResult.Ok(path, stopwatch.Elapsed);
            }
        }
        finally
        {
            // Kamera kaynağını kesinlikle serbest bırak (kilidi aç, LED'i söndür).
            capture.Release();
        }
    }

    private void PreviewCore(CameraSettings camera, Action<byte[]> onFrame, CancellationToken cancellationToken)
    {
        using var capture = OpenCamera(camera.DeviceIndex);
        if (!capture.IsOpened())
        {
            throw new InvalidOperationException($"Kamera {camera.DeviceIndex} açılamadı. Cihaz bağlı mı, başka bir uygulama kullanıyor mu?");
        }

        var warmup = Math.Clamp(camera.WarmupMs, 0, 10_000);
        var sw = Stopwatch.StartNew();
        using var frame = new Mat();
        var parameters = new[]
        {
            new ImageEncodingParam(ImwriteFlags.JpegQuality, 80)
        };

        while (!cancellationToken.IsCancellationRequested)
        {
            if (!capture.Read(frame) || frame.Empty())
            {
                Thread.Sleep(50);
                continue;
            }

            if (sw.ElapsedMilliseconds < warmup)
            {
                continue;
            }

            using var resized = PrepareImage(frame, camera, preview: true);
            var jpeg = resized.ToBytes(".jpg", parameters);
            onFrame(jpeg);
            RaiseFrame(jpeg);

            Thread.Sleep(33); // ~30 fps üst sınır
        }

        capture.Release();
    }

    private static VideoCapture OpenCamera(int deviceIndex)
    {
        // DirectShow önce denenir (Windows'ta en uyumlu), olmazsa MSMF.
        var capture = new VideoCapture(deviceIndex, VideoCaptureAPIs.DSHOW);
        if (!capture.IsOpened())
        {
            capture.Dispose();
            capture = new VideoCapture(deviceIndex, VideoCaptureAPIs.MSMF);
        }

        return capture;
    }

    private static void WarmUp(CameraSettings camera, Stopwatch stopwatch)
    {
        var target = Math.Clamp(camera.WarmupMs, 0, 30_000);
        var remaining = target - (int)stopwatch.ElapsedMilliseconds;
        if (remaining > 0)
        {
            Thread.Sleep(remaining);
        }
    }

    private static Mat PrepareImage(Mat source, CameraSettings camera, bool preview = false)
    {
        var width = Math.Clamp(camera.ResizeWidth, 0, 3840);
        if (preview)
        {
            width = Math.Min(width == 0 ? 1280 : width, 1280);
        }

        if (width <= 0 || source.Width <= width)
        {
            return source.Clone();
        }

        var scale = (double)width / source.Width;
        var height = Math.Max(1, (int)Math.Round(source.Height * scale));

        var resized = new Mat();
        Cv2.Resize(source, resized, new Size(width, height), interpolation: InterpolationFlags.Area);
        return resized;
    }

    private static string BuildFilePath(string directory)
    {
        var stamp = DateTime.Now.ToString(AppConstants.CaptureFileFormat);
        var path = Path.Combine(directory, stamp + ".jpg");

        // Aynı saniyede iki fotoğraf: "-2", "-3"... ekle.
        var counter = 2;
        while (File.Exists(path))
        {
            path = Path.Combine(directory, $"{stamp}-{counter++}.jpg");
        }

        return path;
    }

    private void RaiseFrame(byte[] jpeg)
    {
        var handler = FrameAvailable;
        if (handler is null)
        {
            return;
        }

        lock (_frameLock)
        {
            try
            {
                handler(this, new FrameEventArgs(jpeg, DateTime.Now.Ticks));
            }
            catch
            {
                // Önizleme abonesi hata verirse çekim etkilenmesin.
            }
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _gate.Dispose();
    }
}
