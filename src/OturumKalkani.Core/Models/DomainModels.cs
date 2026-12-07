namespace OturumKalkani.Core.Models;

/// <summary>Fotoğraf çekimini tetikleyen olayın türü.</summary>
public enum CaptureReason
{
    /// <summary>Eşik aşıldı: başarısız oturum açma.</summary>
    FailedLogin = 0,

    /// <summary>Kullanıcı arayüzünden yapılan test çekimi.</summary>
    ManualTest = 1,

    /// <summary>Bildirim testi için çekim.</summary>
    NotificationTest = 2
}

/// <summary>Başarısız giriş olayından çıkarılan bağlam bilgisi.</summary>
public sealed record LoginFailureContext
{
    /// <summary>Bu eşik aşıldığında sayaçtaki toplam hatalı deneme sayısı.</summary>
    public int AttemptCount { get; init; }

    /// <summary>Olayın gerçekleştiği an (yerel saat).</summary>
    public DateTimeOffset OccurredAt { get; init; } = DateTimeOffset.Now;

    /// <summary>Deneme yapılan kullanıcı adı (varsa).</summary>
    public string? UserName { get; init; }

    /// <summary>Oturum açma türü (2 = etkileşimli, 10 = uzak masaüstü...).</summary>
    public int? LogonType { get; init; }

    /// <summary>Kaynak iş istasyonu / IP adresi (varsa).</summary>
    public string? SourceWorkstation { get; init; }

    /// <summary>Kaynak IP adresi (yerel denemelerde "127.0.0.1").</summary>
    public string? SourceAddress { get; init; }

    /// <summary>Windows olay kimliği (4625).</summary>
    public int EventId { get; init; } = 4625;

    /// <summary>Olay günlüğündeki kayıt numarası.</summary>
    public long? RecordId { get; init; }
}

/// <summary>Kaydedilmiş bir fotoğrafın özeti.</summary>
public sealed class CapturedPhoto
{
    public CapturedPhoto(string filePath, DateTimeOffset capturedAt, long sizeBytes)
    {
        FilePath = filePath;
        FileName = Path.GetFileName(filePath);
        CapturedAt = capturedAt;
        SizeBytes = sizeBytes;
    }

    public string FilePath { get; }
    public string FileName { get; }
    public DateTimeOffset CapturedAt { get; }
    public long SizeBytes { get; }

    public string SizeText => SizeBytes < 1024 * 1024
        ? $"{SizeBytes / 1024d:0} KB"
        : $"{SizeBytes / (1024d * 1024d):0.0} MB";
}

/// <summary>Fotoğraf çekimi sonucu.</summary>
public sealed record CaptureResult
{
    public bool Success { get; init; }
    public string? FilePath { get; init; }
    public string? Error { get; init; }
    public TimeSpan Elapsed { get; init; }

    public static CaptureResult Failed(string error, TimeSpan elapsed = default) =>
        new() { Success = false, Error = error, Elapsed = elapsed };

    public static CaptureResult Ok(string filePath, TimeSpan elapsed) =>
        new() { Success = true, FilePath = filePath, Elapsed = elapsed };
}

/// <summary>Tek bir bildirim kanalına gönderim sonucu.</summary>
public sealed record NotificationResult
{
    public required string Channel { get; init; }
    public bool Success { get; init; }
    public string? Message { get; init; }
    public TimeSpan Elapsed { get; init; }
}

/// <summary>Kullanılabilir bir kameranın tanımı.</summary>
public sealed record CameraInfo(int Index, string Name, string? DevicePath = null)
{
    public override string ToString() => Name;
}
