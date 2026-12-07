using System.Diagnostics;
using Microsoft.Extensions.Logging;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;

namespace OturumKalkani.Core.Notifications;

/// <summary>
/// Etkin tüm kanallara bildirimi paralel olarak dağıtır.
/// <para>
/// Hiçbir kanal etkin değilse hiç ağ isteği yapılmaz (fotoğraf yerelde kalır).
/// Kanal hataları yutulur ve günlüğe yazılır; uygulama asla çökmez.
/// </para>
/// </summary>
public sealed class NotificationDispatcher
{
    private readonly IReadOnlyList<INotificationChannel> _channels;
    private readonly FileLogger _logger;
    private readonly ILogger<NotificationDispatcher>? _msLogger;

    public NotificationDispatcher(IEnumerable<INotificationChannel> channels, FileLogger logger, ILogger<NotificationDispatcher>? msLogger = null)
    {
        _channels = channels?.ToList() ?? throw new ArgumentNullException(nameof(channels));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
        _msLogger = msLogger;
    }

    /// <summary>
    /// Kanalları verilen ayarlarla yapılandırır. <see cref="AnyEnabled"/> ve gönderimden önce
    /// mutlaka çağrılmalıdır; aksi hâlde kanallar varsayılan (pasif) ayarlarıyla kalır.
    /// </summary>
    public void Configure(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        foreach (var channel in _channels)
        {
            try
            {
                channel.Configure(settings);
            }
            catch
            {
                // Bir kanalın yapılandırma hatası diğerlerini ve uygulamayı etkilemesin.
            }
        }
    }

    /// <summary>Herhangi bir kanal etkin mi? (Önce <see cref="Configure"/> çağrılmış olmalı.)</summary>
    public bool AnyEnabled => _channels.Any(c => c.IsEnabled);

    /// <summary>Tüm etkin kanallara gönderir ve her kanalın sonucunu döndürür.</summary>
    public async Task<IReadOnlyList<NotificationResult>> DispatchAsync(
        AppSettings settings,
        NotificationContext context,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ArgumentNullException.ThrowIfNull(context);

        // Kanalları filtrelemeden ÖNCE ayarlarla besle; IsEnabled bu ayarlara bakar.
        Configure(settings);

        var active = _channels.Where(c => c.IsEnabled).ToList();
        if (active.Count == 0)
        {
            _logger.Info("Etkin bildirim kanalı yok; fotoğraf yalnızca yerelde bırakıldı.");
            return Array.Empty<NotificationResult>();
        }

        var results = new List<NotificationResult>(active.Count);

        foreach (var channel in active)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var sw = Stopwatch.StartNew();
            NotificationResult result;

            try
            {
                channel.Configure(settings);

                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeout.CancelAfter(TimeSpan.FromSeconds(45));

                result = await channel.SendAsync(context, timeout.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                result = new NotificationResult
                {
                    Channel = channel.DisplayName,
                    Success = false,
                    Message = "Zaman aşımı (45 sn). Ağ bağlantısını kontrol edin.",
                    Elapsed = sw.Elapsed
                };
            }
            catch (Exception ex)
            {
                result = new NotificationResult
                {
                    Channel = channel.DisplayName,
                    Success = false,
                    Message = $"{ex.GetType().Name}: {ex.Message}",
                    Elapsed = sw.Elapsed
                };
            }

            if (result.Success)
            {
                _logger.Info($"Bildirim gönderildi [{result.Channel}]: {result.Message}");
                _msLogger?.LogInformation("Bildirim gönderildi: {Channel}", result.Channel);
            }
            else
            {
                _logger.Warn($"Bildirim gönderilemedi [{result.Channel}]: {result.Message}");
                _msLogger?.LogWarning("Bildirim gönderilemedi: {Channel} - {Message}", result.Channel, result.Message);
            }

            results.Add(result);
        }

        return results;
    }

    /// <summary>Kanalları (isimleriyle) listeler.</summary>
    public IReadOnlyList<INotificationChannel> Channels => _channels;
}
