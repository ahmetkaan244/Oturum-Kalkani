namespace OturumKalkani.Core.Models;

/// <summary>
/// Uygulamanın tüm ayarlarını taşıyan kök model.
/// <c>%ProgramData%\OturumKalkani\appsettings.json</c> dosyasındaki "OturumKalkani" bölümüne eşlenir.
/// Hem servis hem de arayüz bu tek dosyayı paylaşır.
/// </summary>
public sealed class AppSettings
{
    public const string SectionName = "OturumKalkani";

    /// <summary>Servis bölümü: kaç hatalı denemede fotoğraf çekileceği.</summary>
    public TriggerSettings Trigger { get; set; } = new();

    /// <summary>Kamera bölümü.</summary>
    public CameraSettings Camera { get; set; } = new();

    /// <summary>Fotoğrafların kaydedileceği klasör (boş ise varsayılan kullanılır).</summary>
    public string CaptureDirectory { get; set; } = string.Empty;

    /// <summary>Bildirim kanalları.</summary>
    public NotificationSettings Notifications { get; set; } = new();

    /// <summary>Kaydedilen fotoğrafları bu sayıdan fazlaysa en eskiler silinir (0 = sınırsız).</summary>
    public int MaxStoredPhotos { get; set; } = 500;

    /// <summary>Bu günden eski fotoğraflar otomatik silinir (0 = kapalı).</summary>
    public int RetentionDays { get; set; }

    /// <summary>
    /// Ayar dosyası ACL'i yalnızca SYSTEM/Administrators ile sınırlansın mı? Varsayılan kapalı:
    /// açılırsa arayüzün standart kullanıcıyla çalışması ayarları okuyamaz hâle gelebilir.
    /// </summary>
    public bool RestrictSettingsFileAcl { get; set; }

    /// <summary>Güvenlik günlüğü izleme ayarları.</summary>
    public MonitoringSettings Monitoring { get; set; } = new();

    /// <summary>Ayar dosyasını değiştiren arayüz sürümü; sadece bilgi amaçlıdır.</summary>
    public string? LastSavedBy { get; set; }

    /// <summary>Kameranın görüntüsünü kaydetmeden önceki bekleme süresi (ms).</summary>
    public int CameraWarmupMs => Math.Clamp(Camera.WarmupMs, 0, 30_000);

    /// <summary>Fotoğraf çekimini tetikleyen hatalı giriş sayısı.</summary>
    public int FailedLoginThreshold => Math.Clamp(Trigger.FailedLoginThreshold, 1, 100);

    /// <summary>Eşikte çekilecek kare sayısı (1-10).</summary>
    public int EffectiveBurstCount => Math.Clamp(Camera.BurstCount, 1, 10);

    /// <summary>Seri çekimler arası bekleme (0-5000 ms).</summary>
    public int EffectiveBurstIntervalMs => Math.Clamp(Camera.BurstIntervalMs, 0, 5_000);

    /// <summary>Fotoğraf saklama süresi (0-3650 gün; 0 = kapalı).</summary>
    public int EffectiveRetentionDays => Math.Clamp(RetentionDays, 0, 3_650);
}

/// <summary>Hatalı giriş eşiği ayarları.</summary>
public sealed class TriggerSettings
{
    /// <summary>Kaç hatalı giriş denemesinden sonra fotoğraf çekilsin.</summary>
    public int FailedLoginThreshold { get; set; } = 2;

    /// <summary>Başarılı girişte sayaç sıfırlansın mı?</summary>
    public bool ResetCounterOnSuccess { get; set; } = true;

    /// <summary>Eşik aşıldıktan sonra aynı anda en fazla kaç fotoğraf çekilebilir (taşma koruması).</summary>
    public int CooldownSeconds { get; set; } = 3;
}

/// <summary>Kamera ayarları.</summary>
public sealed class CameraSettings
{
    /// <summary>OpenCvSharp cihaz indeksi (0 = birinci kamera).</summary>
    public int DeviceIndex { get; set; }

    /// <summary>Kamera açıldıktan sonra pozlama/otomatik odak için beklenecek süre (ms).</summary>
    public int WarmupMs { get; set; } = 1500;

    /// <summary>Yakalanan fotoğrafın kısa kenarı bu genişliğe ölçeklenir (0 = ölçekleme yok).</summary>
    public int ResizeWidth { get; set; } = 1280;

    /// <summary>JPEG sıkıştırma kalitesi (1-100).</summary>
    public int JpegQuality { get; set; } = 85;

    /// <summary>Bu süre içinde yeni deneme gelirse kamera yeniden açılmaz (ms).</summary>
    public int ReuseWindowMs { get; set; } = 20_000;

    /// <summary>Eşik aşıldığında kaç kare çekileceği (1 = tek fotoğraf).</summary>
    public int BurstCount { get; set; } = 1;

    /// <summary>Seri çekimde iki kare arasındaki bekleme (ms).</summary>
    public int BurstIntervalMs { get; set; } = 300;
}

/// <summary>Bildirim kanallarının bütünü.</summary>
public sealed class NotificationSettings
{
    public TelegramSettings Telegram { get; set; } = new();
    public EmailSettings Email { get; set; } = new();
    public WhatsAppSettings WhatsApp { get; set; } = new();
}

/// <summary>Telegram Bot API kanalı ayarları.</summary>
public sealed class TelegramSettings
{
    public bool Enabled { get; set; }

    /// <summary>BotFather'dan alınan token ("123456:ABC...").</summary>
    public string BotToken { get; set; } = string.Empty;

    /// <summary>Fotoğrafın gönderileceği sohbet kimliği.</summary>
    public string ChatId { get; set; } = string.Empty;

    /// <summary>Özel API kökü (boş ise https://api.telegram.org).</summary>
    public string ApiBaseUrl { get; set; } = "https://api.telegram.org";

    /// <summary>Yazılacak mesaj; {tarih}, {sayi}, {kullanici}, {kamera} değişkenleri desteklenir.</summary>
    public string Caption { get; set; } = "OturumKalkani: {sayi} hatalı giriş denemesi tespit edildi ({tarih}).";
}

/// <summary>SMTP (MailKit) kanalı ayarları.</summary>
public sealed class EmailSettings
{
    public bool Enabled { get; set; }

    public string SmtpHost { get; set; } = string.Empty;
    public int SmtpPort { get; set; } = 587;

    /// <summary>STARTTLS kullan (587) — kapalıysa SslOnConnect kullanılır (465).</summary>
    public bool UseStartTls { get; set; } = true;

    public string UserName { get; set; } = string.Empty;

    /// <summary>Şifre. Dosyada DPAPI ile şifrelenmiş olarak saklanır.</summary>
    public string Password { get; set; } = string.Empty;

    public string From { get; set; } = string.Empty;
    public string To { get; set; } = string.Empty;
    public string Subject { get; set; } = "OturumKalkani - Hatalı giriş uyarısı";
    public string Body { get; set; } = "OturumKalkani {sayi} hatalı giriş denemesi tespit etti. Fotoğraf ekte yer alıyor. ({tarih})";
}

/// <summary>WhatsApp kanalı ayarları (Meta Cloud API veya Twilio).</summary>
public sealed class WhatsAppSettings
{
    public bool Enabled { get; set; }

    /// <summary>Sağlayıcı: "Meta" veya "Twilio".</summary>
    public WhatsAppProvider Provider { get; set; } = WhatsAppProvider.Meta;

    // --- Meta Cloud API ---
    public string PhoneNumberId { get; set; } = string.Empty;

    /// <summary>Meta kalıcı erişim tokenı. Dosyada DPAPI ile şifrelenir.</summary>
    public string AccessToken { get; set; } = string.Empty;

    public string ApiVersion { get; set; } = "v20.0";

    // --- Twilio ---
    public string AccountSid { get; set; } = string.Empty;

    /// <summary>Twilio Auth Token. Dosyada DPAPI ile şifrelenir.</summary>
    public string AuthToken { get; set; } = string.Empty;

    public string FromNumber { get; set; } = string.Empty;

    // --- Ortak ---
    /// <summary>Alıcı numara, uluslararası biçimde (ör. +905551112233).</summary>
    public string ToNumber { get; set; } = string.Empty;

    public string Caption { get; set; } = "OturumKalkani: {sayi} hatalı giriş denemesi tespit edildi ({tarih}).";

    /// <summary>Meta için şablon adı; boşsa 24 saatlik pencerede serbest metin denenir.</summary>
    public string TemplateName { get; set; } = string.Empty;

    public string TemplateLanguage { get; set; } = "tr";
}

/// <summary>WhatsApp sağlayıcı seçenekleri.</summary>
public enum WhatsAppProvider
{
    Meta = 0,
    Twilio = 1
}
