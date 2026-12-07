using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Notifications;

namespace OturumKalkani.Service.Capture;

/// <summary>
/// Eşik aşıldığında fotoğraf çekip bildirimleri gönderen iş akışı.
/// Kamera çekimi ve bildirim gönderimi birbirinden bağımsızdır: bildirim başarısız olsa da
/// fotoğraf yerelde kalır.
/// </summary>
public sealed class IntrusionCaptureHandler
{
    private readonly ICameraCaptureService _camera;
    private readonly NotificationDispatcher _dispatcher;
    private readonly FileLogger _logger;
    private readonly SemaphoreSlim _throttle = new(1, 1);
    private DateTime _lastCapture = DateTime.MinValue;

    public IntrusionCaptureHandler(ICameraCaptureService camera, NotificationDispatcher dispatcher, FileLogger logger)
    {
        _camera = camera ?? throw new ArgumentNullException(nameof(camera));
        _dispatcher = dispatcher ?? throw new ArgumentNullException(nameof(dispatcher));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    /// <summary>
    /// Fotoğraf çeker, dosyayı kaydeder ve etkin bildirim kanallarına gönderir.
    /// Aynı anda tek bir çekim çalışır (kamera kaynağı paylaşılamaz).
    /// </summary>
    public async Task HandleAsync(AppSettings settings, LoginFailureContext context, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);

        var cooldown = TimeSpan.FromSeconds(Math.Clamp(settings.Trigger.CooldownSeconds, 0, 60));
        if (DateTime.UtcNow - _lastCapture < cooldown)
        {
            _logger.Info("Soğuma süresi dolmadığı için çekim atlandı.");
            return;
        }

        if (!await _throttle.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken).ConfigureAwait(false))
        {
            _logger.Warn("Önceki çekim hâlâ sürüyor; yeni çekim atlandı.");
            return;
        }

        try
        {
            var directory = string.IsNullOrWhiteSpace(settings.CaptureDirectory)
                ? Core.Configuration.AppConstants.DefaultCaptureDirectory
                : settings.CaptureDirectory;

            var burst = settings.EffectiveBurstCount;
            _logger.Info($"Eşik aşıldı ({context.AttemptCount} hatalı giriş). Fotoğraf çekiliyor: kamera {settings.Camera.DeviceIndex}, kare: {burst}");

            // Seri çekim: ayarlanabilir sayıda kare. İlk başarılı kare bildirime eklenir.
            CaptureResult? capture = null;
            for (var index = 0; index < burst; index++)
            {
                var frame = await _camera.CaptureAsync(settings.Camera, directory, cancellationToken).ConfigureAwait(false);
                if (frame.Success)
                {
                    capture ??= frame;
                }
                else
                {
                    _logger.Warn($"Fotoğraf çekilemedi ({index + 1}/{burst}): {frame.Error}");
                }

                if (index < burst - 1)
                {
                    var delay = settings.EffectiveBurstIntervalMs;
                    if (delay > 0)
                    {
                        await Task.Delay(delay, cancellationToken).ConfigureAwait(false);
                    }
                }
            }

            if (capture is null)
            {
                _logger.Warn("Seri çekimde hiçbir fotoğraf kaydedilemedi.");
                return;
            }

            _lastCapture = DateTime.UtcNow;

            try
            {
                CleanupOldPhotos(directory, settings.MaxStoredPhotos, settings.EffectiveRetentionDays);
            }
            catch (Exception ex)
            {
                _logger.Warn($"Eski fotoğraflar temizlenemedi: {ex.Message}");
            }

            // Kanalları gönderimden önce ayarlarla besle; AnyEnabled aksi hâlde varsayılan
            // (pasif) durumu okur ve bildirimler hiç gönderilmez.
            _dispatcher.Configure(settings);
            if (!_dispatcher.AnyEnabled)
            {
                _logger.Info("Bildirim kanalları pasif; fotoğraf yalnızca yerel diskte tutuldu.");
                return;
            }

            var notificationContext = new NotificationContext
            {
                PhotoPath = capture.FilePath,
                AttemptCount = context.AttemptCount,
                OccurredAt = context.OccurredAt,
                UserName = context.UserName,
                MachineName = Environment.MachineName,
                CameraName = $"Kamera {settings.Camera.DeviceIndex}"
            };

            await _dispatcher.DispatchAsync(settings, notificationContext, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            _logger.Info("Çekim iş akışı servis durdurulduğu için iptal edildi.");
        }
        catch (Exception ex)
        {
            _logger.Error("Çekim iş akışında beklenmeyen hata.", ex);
        }
        finally
        {
            _throttle.Release();
        }
    }

    /// <summary>
    /// Klasörde saklama kurallarını uygular: <paramref name="retentionDays"/> günden eski
    /// fotoğrafları ve <paramref name="maxPhotos"/> sınırını aşan en eskileri siler.
    /// Her ikisi de 0 ise hiçbir şey yapmaz.
    /// </summary>
    internal void CleanupOldPhotos(string directory, int maxPhotos, int retentionDays)
    {
        if ((maxPhotos <= 0 && retentionDays <= 0) || !Directory.Exists(directory))
        {
            return;
        }

        var files = new DirectoryInfo(directory)
            .GetFiles("*.jpg", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.CreationTimeUtc)
            .ToList();

        var cutoff = retentionDays > 0 ? DateTime.UtcNow.AddDays(-retentionDays) : DateTime.MinValue;

        var toDelete = new List<FileInfo>();
        if (retentionDays > 0)
        {
            toDelete.AddRange(files.Where(f => f.CreationTimeUtc < cutoff));
        }

        if (maxPhotos > 0)
        {
            var remaining = files.Where(f => f.CreationTimeUtc >= cutoff)
                                 .Skip(maxPhotos);
            toDelete.AddRange(remaining);
        }

        foreach (var file in toDelete.Distinct())
        {
            try
            {
                file.Delete();
                _logger.Info($"Eski fotoğraf silindi ({file.Name}).");
            }
            catch (Exception ex)
            {
                _logger.Warn($"Fotoğraf silinemedi ({file.Name}): {ex.Message}");
            }
        }
    }
}
