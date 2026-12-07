using Microsoft.Extensions.DependencyInjection;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Notifications.Channels;

namespace OturumKalkani.Core.Notifications;

/// <summary>Bildirim sisteminin bağımlılık enjeksiyonu kaydı.</summary>
public static class NotificationServiceCollectionExtensions
{
    /// <summary>Bildirim kanallarını ve dağıtıcıyı kaydeder.</summary>
    public static IServiceCollection AddOturumKalkaniNotifications(this IServiceCollection services)
    {
        services.AddHttpClient();

        services.AddSingleton<INotificationChannel>(sp => new TelegramNotificationChannel(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("telegram"),
            sp.GetRequiredService<FileLogger>()));

        services.AddSingleton<INotificationChannel>(sp => new EmailNotificationChannel(
            sp.GetRequiredService<FileLogger>()));

        services.AddSingleton<INotificationChannel>(sp => new WhatsAppNotificationChannel(
            sp.GetRequiredService<IHttpClientFactory>().CreateClient("whatsapp"),
            sp.GetRequiredService<FileLogger>()));

        services.AddSingleton<NotificationDispatcher>();
        return services;
    }
}
