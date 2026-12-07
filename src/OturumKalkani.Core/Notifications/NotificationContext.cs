namespace OturumKalkani.Core.Notifications;

/// <summary>Bildirim gönderimi sırasında kullanılan değişkenler.</summary>
public sealed class NotificationContext
{
    /// <summary>Eklenecek fotoğrafın yolu (yoksa yalnızca metin gönderilir).</summary>
    public string? PhotoPath { get; init; }

    /// <summary>Eşiği aşan hatalı giriş sayısı.</summary>
    public int AttemptCount { get; init; }

    /// <summary>Olay zamanı.</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Kullanıcı adı (varsa).</summary>
    public string? UserName { get; init; }

    /// <summary>Makine adı.</summary>
    public string MachineName { get; init; } = Environment.MachineName;

    /// <summary>Kamera adı (varsa).</summary>
    public string? CameraName { get; init; }

    /// <summary>Kanalın varsayılan metin şablonu; boşsa kanal kendi şablonunu kullanır.</summary>
    public string? TemplateOverride { get; init; }

    /// <summary>Metin şablonundaki değişkenleri doldurur.</summary>
    public string Render(string? template)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            template = "OturumKalkani: {sayi} hatalı giriş denemesi tespit edildi ({tarih}).";
        }

        return template
            .Replace("{sayi}", AttemptCount.ToString(), StringComparison.OrdinalIgnoreCase)
            .Replace("{tarih}", OccurredAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss"), StringComparison.OrdinalIgnoreCase)
            .Replace("{kullanici}", string.IsNullOrWhiteSpace(UserName) ? "bilinmiyor" : UserName, StringComparison.OrdinalIgnoreCase)
            .Replace("{makine}", MachineName, StringComparison.OrdinalIgnoreCase)
            .Replace("{kamera}", string.IsNullOrWhiteSpace(CameraName) ? "-" : CameraName, StringComparison.OrdinalIgnoreCase);
    }
}
