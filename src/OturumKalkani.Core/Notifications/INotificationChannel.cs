using OturumKalkani.Core.Models;

namespace OturumKalkani.Core.Notifications;

/// <summary>
/// Bildirim kanalı sözleşmesi. Her kanal (Telegram, e-posta, WhatsApp) bunu bağımsız uygular;
/// böylece yeni bir kanal eklemek mevcut kodu değiştirmeyi gerektirmez (OCP).
/// </summary>
public interface INotificationChannel
{
    /// <summary>Kanaldaki ayarlara göre kanalın etkin olup olmadığı.</summary>
    bool IsEnabled { get; }

    /// <summary>Günlüklerde ve arayüzde gösterilecek kanal adı.</summary>
    string DisplayName { get; }

    /// <summary>Verilen ayarlarla kanalı yapılandırır (her gönderimden önce çağrılır).</summary>
    void Configure(AppSettings settings);

    /// <summary>Bildirimi gönderir. Hata fırlatmaz; sonucu döndürür.</summary>
    Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default);
}
