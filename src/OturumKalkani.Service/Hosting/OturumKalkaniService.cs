using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Monitoring;
using OturumKalkani.Service.Capture;
using OturumKalkani.Service.Monitoring;

namespace OturumKalkani.Service.Hosting;

/// <summary>
/// OturumKalkani arka plan servisi (<see cref="OturumKalkaniService"/>).
/// <para>
/// <see cref="EventLogWatcher"/> tabanlı güvenlik günlüğü izleyicisini yönetir; ayarları
/// <see cref="IOptionsMonitor{T}"/> ile izler, böylece appsettings.json değişince yeniden
/// başlatma gerekmez.
/// </para>
/// </summary>
public sealed class OturumKalkaniService : BackgroundService
{
    private readonly IOptionsMonitor<AppSettings> _settings;
    private readonly SecurityLogMonitor _monitor;
    private readonly FailedLoginCounter _counter;
    private readonly IntrusionCaptureHandler _captureHandler;
    private readonly FileLogger _logger;
    private readonly ILogger<OturumKalkaniService> _msLogger;
    private readonly SemaphoreSlim _workGate = new(1, 1);
    private readonly IDisposable? _settingsSubscription;
    private DateTime _lastRetry = DateTime.MinValue;
    private volatile bool _initialized;
    private long _failedEventCount;

    public OturumKalkaniService(
        IOptionsMonitor<AppSettings> settings,
        SecurityLogMonitor monitor,
        FailedLoginCounter counter,
        IntrusionCaptureHandler captureHandler,
        FileLogger logger,
        ILogger<OturumKalkaniService> msLogger)
    {
        _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        _monitor = monitor ?? throw new ArgumentNullException(nameof(monitor));
        _counter = counter ?? throw new ArgumentNullException(nameof(counter));
        _captureHandler = captureHandler ?? throw new ArgumentNullException(nameof(captureHandler));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _msLogger = msLogger ?? throw new ArgumentNullException(nameof(msLogger));

        _monitor.FailedLoginDetected += OnFailedLogin;
        _monitor.SuccessfulLoginDetected += OnSuccessfulLogin;
        _counter.ThresholdReached += OnThresholdReached;

        // Ayar dosyası değiştiğinde bilgilendirme (IOptionsMonitor.OnChange).
        _settingsSubscription = _settings.OnChange(OnSettingsChanged);
    }

    /// <summary>Servis çalışıyor mu?</summary>
    public bool IsRunning => _initialized;

    /// <summary>İzleyici etkin mi?</summary>
    public bool IsWatching => _monitor.IsWatching;

    /// <summary>Servis durum özeti (günlüğe ve arayüze).</summary>
    public string StatusText => _monitor.IsWatching
        ? "Çalışıyor: güvenlik günlüğü izleniyor."
        : $"Çalışıyor: izleyici etkin değil. {_monitor.LastError}";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.Info($"Oturum Kalkanı servisi başladı. Oturum kimliği: {Core.Security.WindowsIdentityHelper.CurrentSessionId()}, " +
                     $"kullanıcı: {Core.Security.WindowsIdentityHelper.CurrentUserName()}");

        try
        {
            StartMonitorWithLogging();
            _initialized = true;
            WriteHealth();

            // Ana döngü: izleyici sağlığını denetler ve ayarlanabilir aralıkla sağlık raporu yazar.
            // Olaylar ayrı iş parçacıklarında işlenir.
            while (!stoppingToken.IsCancellationRequested)
            {
                if (!_monitor.IsWatching && DateTime.UtcNow - _lastRetry > TimeSpan.FromMinutes(2))
                {
                    _lastRetry = DateTime.UtcNow;
                    _logger.Warn("İzleyici etkin değil, yeniden kuruluyor.");
                    StartMonitorWithLogging();
                }

                WriteHealth();

                var interval = _settings.CurrentValue.Monitoring.EffectiveHealthReportIntervalSeconds;
                await Task.Delay(TimeSpan.FromSeconds(interval), stoppingToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // Normal kapanış.
        }
        catch (Exception ex)
        {
            _logger.Error("Servis ana döngüsünde hata.", ex);
            throw;
        }
        finally
        {
            _monitor.Stop();
            _logger.Info("Oturum Kalkanı servisi durdu.");
        }
    }

    public override async Task StopAsync(CancellationToken cancellationToken)
    {
        _logger.Info("Servis durduruluyor...");
        _monitor.Stop();
        await base.StopAsync(cancellationToken).ConfigureAwait(false);
    }

    private void StartMonitorWithLogging()
    {
        if (!_monitor.Start(_settings.CurrentValue.Monitoring))
        {
            _logger.Warn(_monitor.LastError ?? "Güvenlik günlüğü izlenemiyor.");
            _msLogger.LogWarning("Güvenlik günlüğü izlenemiyor: {Error}", _monitor.LastError);
        }
    }

    private void OnFailedLogin(object? sender, LoginFailureContext context)
    {
        try
        {
            var settings = _settings.CurrentValue;
            Interlocked.Increment(ref _failedEventCount);
            _counter.RegisterFailure(context, settings.FailedLoginThreshold);
            _logger.Info($"Hatalı giriş sayacı: {_counter.Count}/{settings.FailedLoginThreshold}");
        }
        catch (Exception ex)
        {
            _logger.Error("Hatalı giriş işlenirken hata.", ex);
        }
    }

    private void OnSuccessfulLogin(object? sender, DateTimeOffset occurredAt)
    {
        try
        {
            var settings = _settings.CurrentValue;
            if (!settings.Trigger.ResetCounterOnSuccess)
            {
                return;
            }

            // Not: "gerçek oturum açma" filtresi SecurityLogMonitor tarafında yapılır
            // (makine hesapları, NTLM doğrulamaları vb. zaten elenir). Burada ek bir
            // "aynı hesap" denetimi yapılmaz; servis hesabı (SYSTEM) ile karşılaştırma
            // her zaman doğru döneceği için sayaç hiç sıfırlanmazdı.
            if (_counter.Count > 0)
            {
                _logger.Info("Başarılı giriş algılandı, sayaç sıfırlandı.");
            }

            _counter.Reset();
        }
        catch (Exception ex)
        {
            _logger.Error("Başarılı giriş işlenirken hata.", ex);
        }
    }

    private async void OnThresholdReached(object? sender, LoginFailureContext context)
    {
        // async void: olay işleyicisi olduğu için kabul edilir, tüm istisnalar içeride yakalanır.
        if (!await _workGate.WaitAsync(TimeSpan.Zero).ConfigureAwait(false))
        {
            _logger.Warn("Önceki çekim iş akışı sürüyor; eşik olayı atlandı.");
            return;
        }

        try
        {
            var settings = _settings.CurrentValue;
            await _captureHandler.HandleAsync(settings, context, CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.Error("Eşik olayı işlenirken hata.", ex);
        }
        finally
        {
            _workGate.Release();
        }
    }

    private void OnSettingsChanged(AppSettings settings, string? name)
    {
        _logger.Info($"Ayarlar yeniden yüklendi (eşik: {settings.FailedLoginThreshold}, kamera: {settings.Camera.DeviceIndex}, " +
                     $"kayıt klasörü: {settings.CaptureDirectory}, saklama: {settings.EffectiveRetentionDays} gün).");

        // İzleme ayarları (olay kimlikleri, istisnalar) değişmiş olabilir: izleyiciyi yeniden kur.
        try
        {
            StartMonitorWithLogging();
            WriteHealth();
        }
        catch (Exception ex)
        {
            _logger.Warn($"İzleyici yeni ayarlarla yeniden kurulamadı: {ex.Message}");
        }
    }

    /// <summary>Servisin sağlık durumunu arayüzün okuyacağı dosyaya yazar.</summary>
    private void WriteHealth()
    {
        HealthStatusStore.TryWrite(AppConstants.HealthFilePath, new HealthStatus
        {
            UpdatedUtc = DateTimeOffset.UtcNow,
            IsWatching = _monitor.IsWatching,
            LastError = _monitor.LastError,
            FailedEventCount = Interlocked.Read(ref _failedEventCount)
        });
    }

    public override void Dispose()
    {
        _settingsSubscription?.Dispose();
        _monitor.FailedLoginDetected -= OnFailedLogin;
        _monitor.SuccessfulLoginDetected -= OnSuccessfulLogin;
        _counter.ThresholdReached -= OnThresholdReached;
        _workGate.Dispose();
        base.Dispose();
    }
}
