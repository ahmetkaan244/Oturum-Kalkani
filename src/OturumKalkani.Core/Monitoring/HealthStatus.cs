using System.Text.Json;
using System.Text.Json.Serialization;

namespace OturumKalkani.Core.Monitoring;

/// <summary>
/// Servisin çalışma sağlığını arayüze taşımak için yazdığı durum raporu.
/// Arayüz bu dosyayı okuyarak "izleme gerçekten çalışıyor mu" sorusunu yanıtlar.
/// </summary>
public sealed record HealthStatus
{
    /// <summary>Raporun yazıldığı an (UTC).</summary>
    public DateTimeOffset UpdatedUtc { get; init; } = DateTimeOffset.UtcNow;

    /// <summary>Güvenlik günlüğü şu an izleniyor mu?</summary>
    public bool IsWatching { get; init; }

    /// <summary>İzleme yoksa son hata.</summary>
    public string? LastError { get; init; }

    /// <summary>Servisin gördüğü toplam hatalı olay sayısı.</summary>
    public long FailedEventCount { get; init; }

    /// <summary>İnsan okunur özet (dosyaya yazılmaz).</summary>
    [JsonIgnore]
    public string Summary => IsWatching
        ? $"İzleme etkin · son rapor {UpdatedUtc.ToLocalTime():HH:mm:ss}"
        : $"İzleme DURDU · {LastError ?? "bilinmeyen hata"}";
}

/// <summary>Sağlık raporunu atomik olarak yazan/okuyan küçük yardımcı.</summary>
public static class HealthStatusStore
{
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };

    /// <summary>Raporu yazar. Hata fırlatmaz (yazılamazsa sessizce geçer).</summary>
    public static bool TryWrite(string path, HealthStatus status)
    {
        try
        {
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(directory))
            {
                Directory.CreateDirectory(directory);
            }

            var temp = path + ".tmp";
            File.WriteAllText(temp, JsonSerializer.Serialize(status, Options));
            File.Move(temp, path, overwrite: true);
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Raporu okur; dosya yoksa/bozuksa <c>null</c> döner.</summary>
    public static HealthStatus? Read(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }

            return JsonSerializer.Deserialize<HealthStatus>(File.ReadAllText(path), Options);
        }
        catch
        {
            return null;
        }
    }
}
