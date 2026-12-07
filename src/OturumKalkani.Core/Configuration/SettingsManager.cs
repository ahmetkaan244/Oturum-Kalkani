using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Configuration;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Security;

namespace OturumKalkani.Core.Configuration;

/// <summary>
/// %ProgramData%\OturumKalkani\appsettings.json dosyasını okuyup yazan ortak yapılandırma yöneticisi.
/// <para>
/// Servis dosyayı <c>reloadOnChange: true</c> ile izler (IOptionsMonitor), arayüz ise aynı dosyaya
/// atomik olarak yazar. Şifre ve token alanları diske yazılmadan önce DPAPI ile şifrelenir.
/// </para>
/// </summary>
public static class SettingsManager
{
    private static readonly JsonSerializerOptions WriteOptions = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
        Converters = { new JsonStringEnumConverter() }
    };

    private static readonly object FileLock = new();

    /// <summary>Dosya yoksa varsayılan ayarlarla oluşturur ve döndürür.</summary>
    public static AppSettings LoadOrCreate(string? settingsPath = null)
    {
        var path = settingsPath ?? AppConstants.SettingsFilePath;

        if (!File.Exists(path))
        {
            var defaults = CreateDefaults();
            TrySave(defaults, path);
            return defaults;
        }

        try
        {
            return Load(path);
        }
        catch (Exception)
        {
            // Bozuk dosya servisi kilitlemesin: yedekle, varsayılana dön.
            TryBackup(path);
            var defaults = CreateDefaults();
            TrySave(defaults, path);
            return defaults;
        }
    }

    /// <summary>Dosyayı okur ve şifreli alanları çözer.</summary>
    public static AppSettings Load(string? settingsPath = null)
    {
        var path = settingsPath ?? AppConstants.SettingsFilePath;

        var configuration = new ConfigurationBuilder()
            .AddJsonFile(path, optional: true, reloadOnChange: false)
            .Build();

        var settings = new AppSettings();
        configuration.GetSection(AppSettings.SectionName).Bind(settings);
        ApplyDefaults(settings);
        return settings;
    }

    /// <summary>Ayar dosyasının ham (şifre çözülmüş) hâlini kaydeder.</summary>
    public static void Save(AppSettings settings, string? settingsPath = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        ApplyDefaults(settings);
        SaveInternal(settings, settingsPath ?? AppConstants.SettingsFilePath);
    }

    /// <summary>Servis için dosya izleyicili yapılandırma oluşturur.</summary>
    public static IConfigurationRoot BuildReloadableConfiguration(string? settingsPath = null)
    {
        var path = settingsPath ?? AppConstants.SettingsFilePath;

        var directory = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        if (!File.Exists(path))
        {
            Save(CreateDefaults(), path);
        }

        return new ConfigurationBuilder()
            .AddJsonFile(path, optional: true, reloadOnChange: true)
            .Build();
    }

    /// <summary>Dosyayı belleğe bağlamadan, yalnızca diskteki içeriği okur (elle yeniden yükleme için).</summary>
    public static AppSettings Reload(string? settingsPath = null)
    {
        lock (FileLock)
        {
            return Load(settingsPath);
        }
    }

    /// <summary>Varsayılan ayarları üretir (tüm kanallar pasif).</summary>
    public static AppSettings CreateDefaults() => new()
    {
        Trigger = new TriggerSettings { FailedLoginThreshold = 2, ResetCounterOnSuccess = true, CooldownSeconds = 3 },
        Camera = new CameraSettings
        {
            DeviceIndex = 0,
            WarmupMs = 1500,
            ResizeWidth = 1280,
            JpegQuality = 85,
            BurstCount = 1,
            BurstIntervalMs = 300
        },
        Monitoring = new MonitoringSettings
        {
            HealthReportIntervalSeconds = 30,
            IncludeKerberosFailures = true,
            IncludeAccountLockouts = true,
            IncludeExplicitCredentialLogons = false
        },
        CaptureDirectory = AppConstants.DefaultCaptureDirectory,
        MaxStoredPhotos = 500,
        RetentionDays = 0,
        RestrictSettingsFileAcl = false,
        Notifications = new NotificationSettings
        {
            Telegram = new TelegramSettings { Enabled = false },
            Email = new EmailSettings { Enabled = false, SmtpPort = 587, UseStartTls = true },
            WhatsApp = new WhatsAppSettings { Enabled = false, Provider = WhatsAppProvider.Meta }
        }
    };

    /// <summary>Boş kalan alanları güvenli varsayılanlarla doldurur.</summary>
    public static void ApplyDefaults(AppSettings settings)
    {
        settings.Trigger ??= new TriggerSettings();
        settings.Camera ??= new CameraSettings();
        settings.Monitoring ??= new MonitoringSettings();
        settings.Notifications ??= new NotificationSettings();
        settings.Notifications.Telegram ??= new TelegramSettings();
        settings.Notifications.Email ??= new EmailSettings();
        settings.Notifications.WhatsApp ??= new WhatsAppSettings();

        if (settings.Trigger.FailedLoginThreshold <= 0)
        {
            settings.Trigger.FailedLoginThreshold = 2;
        }

        if (settings.Camera.WarmupMs < 0)
        {
            settings.Camera.WarmupMs = 0;
        }

        if (settings.Camera.DeviceIndex < 0)
        {
            settings.Camera.DeviceIndex = 0;
        }

        if (settings.Camera.JpegQuality is < 1 or > 100)
        {
            settings.Camera.JpegQuality = 85;
        }

        if (string.IsNullOrWhiteSpace(settings.CaptureDirectory))
        {
            settings.CaptureDirectory = AppConstants.DefaultCaptureDirectory;
        }

        if (settings.MaxStoredPhotos < 0)
        {
            settings.MaxStoredPhotos = 0;
        }

        if (settings.RetentionDays < 0)
        {
            settings.RetentionDays = 0;
        }

        if (settings.Camera.BurstCount is < 1 or > 10)
        {
            settings.Camera.BurstCount = Math.Clamp(settings.Camera.BurstCount, 1, 10);
        }

        if (settings.Camera.BurstIntervalMs is < 0 or > 5_000)
        {
            settings.Camera.BurstIntervalMs = Math.Clamp(settings.Camera.BurstIntervalMs, 0, 5_000);
        }

        settings.Monitoring.Normalize();
        if (settings.Monitoring.HealthReportIntervalSeconds is < 5 or > 3600)
        {
            settings.Monitoring.HealthReportIntervalSeconds =
                Math.Clamp(settings.Monitoring.HealthReportIntervalSeconds, 5, 3600);
        }

        var email = settings.Notifications.Email;
        if (email.SmtpPort is <= 0 or > 65535)
        {
            email.SmtpPort = 587;
        }

        if (string.IsNullOrWhiteSpace(email.From))
        {
            email.From = email.UserName;
        }

        var telegram = settings.Notifications.Telegram;
        if (string.IsNullOrWhiteSpace(telegram.ApiBaseUrl))
        {
            telegram.ApiBaseUrl = "https://api.telegram.org";
        }

        var whatsApp = settings.Notifications.WhatsApp;
        if (string.IsNullOrWhiteSpace(whatsApp.ApiVersion))
        {
            whatsApp.ApiVersion = "v20.0";
        }
    }

    private static void SaveInternal(AppSettings settings, string path)
    {
        lock (FileLock)
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            // Diske yazmadan önce gizli alanları şifrele (kopya üzerinde çalış, çağıranı kirletme).
            var toWrite = Clone(settings);
            toWrite.Notifications.Email.Password = SecretProtector.Protect(toWrite.Notifications.Email.Password);
            toWrite.Notifications.Telegram.BotToken = SecretProtector.Protect(toWrite.Notifications.Telegram.BotToken);
            toWrite.Notifications.WhatsApp.AccessToken = SecretProtector.Protect(toWrite.Notifications.WhatsApp.AccessToken);
            toWrite.Notifications.WhatsApp.AuthToken = SecretProtector.Protect(toWrite.Notifications.WhatsApp.AuthToken);
            toWrite.LastSavedBy = $"{Environment.MachineName}\\{Environment.UserName}";

            var wrapper = new Dictionary<string, object> { [AppSettings.SectionName] = toWrite };
            var json = JsonSerializer.Serialize(wrapper, WriteOptions);

            // Atomik yazım: önce .tmp dosyasına yaz, sonra yerine taşı.
            var tempPath = path + ".tmp";
            File.WriteAllText(tempPath, json);
            File.Move(tempPath, path, overwrite: true);

            // İsteğe bağlı: dosyayı yalnızca SYSTEM/Administrators okuyabilsin (yönetici gerekir).
            if (settings.RestrictSettingsFileAcl)
            {
                SettingsFileAcl.TryRestrictToSystemAndAdministrators(path);
            }
        }
    }

    private static bool TrySave(AppSettings settings, string path)
    {
        try
        {
            SaveInternal(settings, path);
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (IOException)
        {
            return false;
        }
    }

    private static void TryBackup(string path)
    {
        try
        {
            var backup = $"{path}.bozuk-{DateTime.Now:yyyyMMddHHmmss}.bak";
            File.Copy(path, backup, overwrite: true);
        }
        catch
        {
            // Yedek alınamazsa sorun değil; aşağıda varsayılan yazılacak.
        }
    }

    private static AppSettings Clone(AppSettings source)
    {
        var json = JsonSerializer.Serialize(source, WriteOptions);
        var clone = JsonSerializer.Deserialize<AppSettings>(json, WriteOptions) ?? CreateDefaults();
        return clone;
    }
}
