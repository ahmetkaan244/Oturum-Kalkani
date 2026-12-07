namespace OturumKalkani.Core.Configuration;

/// <summary>
/// Uygulama genelinde kullanılan sabitler (yollar, servis kimliği, dosya adları).
/// Servis ve arayüz bu değerleri paylaşır.
/// </summary>
public static class AppConstants
{
    public const string AppName = "OturumKalkani";

    /// <summary>Servisin Windows'taki görünen adı.</summary>
    public const string ServiceDisplayName = "Oturum Kalkanı Güvenlik Servisi";

    /// <summary>Servisin Windows'taki iç adı (sc.exe ile kullanılır).</summary>
    public const string ServiceName = "OturumKalkaniService";

    public const string ServiceDescription =
        "Windows Güvenlik Günlüğü'nü izler, hatalı oturum açma denemelerinde kameradan fotoğraf çeker ve bildirim gönderir.";

    public const string SettingsFileName = "appsettings.json";
    public const string LogFileName = "oturumkalkani.log";
    public const string DefaultCaptureFolderName = "Captures";

    public const string Manufacturer = "Oturum Kalkanı";

    /// <summary>Veri kökü: %ProgramData%\OturumKalkani</summary>
    public static string ProgramDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), AppName);

    /// <summary>Servis ve arayüzün paylaştığı ayar dosyası.</summary>
    public static string SettingsFilePath => Path.Combine(ProgramDataDirectory, SettingsFileName);

    /// <summary>Servis günlük dosyası.</summary>
    public static string LogFilePath => Path.Combine(ProgramDataDirectory, "Logs", LogFileName);

    /// <summary>Servisin sağlık durumunu arayüze bildirdiği dosya.</summary>
    public static string HealthFilePath => Path.Combine(ProgramDataDirectory, "service-health.json");

    /// <summary>Varsayılan fotoğraf klasörü.</summary>
    public static string DefaultCaptureDirectory => Path.Combine(ProgramDataDirectory, DefaultCaptureFolderName);

    /// <summary>Arayüzün çalıştığı kullanıcının yerel kurulum klasörü.</summary>
    public static string LocalAppDataDirectory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), AppName);

    /// <summary>Fotoğraf adı biçimi: yyyy-MM-dd_HH-mm-ss.jpg</summary>
    public const string CaptureFileFormat = "yyyy-MM-dd_HH-mm-ss";

    /// <summary>Servisin kurulu olduğu varsayılan yol (arayüz yanındaki publish klasörü).</summary>
    public static string DefaultServiceInstallDirectory => Path.Combine(ProgramFilesDirectory, AppName, "Service");

    public static string ProgramFilesDirectory =>
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
}
