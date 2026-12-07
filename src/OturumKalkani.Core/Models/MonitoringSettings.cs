namespace OturumKalkani.Core.Models;

/// <summary>
/// Güvenlik günlüğü izleme ayarları: hangi olayların sayılacağı, hangi kullanıcı/kaynakların
/// yok sayılacağı ve sağlık raporu sıklığı. Tüm alanlar appsettings.json'dan değiştirilebilir.
/// </summary>
public sealed class MonitoringSettings
{
    /// <summary>Servis sağlık durumunu kaç saniyede bir raporlasın.</summary>
    public int HealthReportIntervalSeconds { get; set; } = 30;

    /// <summary>4771 (Kerberos ön kimlik doğrulama hatası) sayılsın mı?</summary>
    public bool IncludeKerberosFailures { get; set; } = true;

    /// <summary>4740 (hesap kilitlendi) sayılsın mı?</summary>
    public bool IncludeAccountLockouts { get; set; } = true;

    /// <summary>4648 (açık kimlik bilgisiyle oturum açma) sayılsın mı? Varsayılan kapalı.</summary>
    public bool IncludeExplicitCredentialLogons { get; set; }

    /// <summary>
    /// Yok sayılacak kullanıcı adları (büyük/küçük harf duyarsız). Sondaki "*" joker desteklenir:
    /// "svc_*" gibi.
    /// </summary>
    public List<string> IgnoredUsers { get; set; } = new();

    /// <summary>Yok sayılacak kaynak IP/adresleri. Sondaki "*" joker desteklenir: "10.0.*".</summary>
    public List<string> IgnoredSourceAddresses { get; set; } = new();

    /// <summary>Sayılan başarısız olay kimlikleri (4625 her zaman dahil).</summary>
    public IReadOnlyList<int> FailureEventIds
    {
        get
        {
            var ids = new List<int> { 4625 };
            if (IncludeKerberosFailures)
            {
                ids.Add(4771);
            }

            if (IncludeAccountLockouts)
            {
                ids.Add(4740);
            }

            if (IncludeExplicitCredentialLogons)
            {
                ids.Add(4648);
            }

            return ids;
        }
    }

    /// <summary>Sağlık raporu aralığını güvenli sınırlara çeker.</summary>
    public int EffectiveHealthReportIntervalSeconds => Math.Clamp(HealthReportIntervalSeconds, 5, 3600);

    /// <summary>Verilen kullanıcı ve kaynak adresi yok sayılan listelerde mi?</summary>
    public bool IsIgnored(string? userName, string? sourceAddress)
        => MatchesAny(IgnoredUsers, userName) || MatchesAny(IgnoredSourceAddresses, sourceAddress);

    private static bool MatchesAny(IEnumerable<string>? patterns, string? value)
    {
        if (patterns is null || string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        foreach (var raw in patterns)
        {
            var pattern = raw?.Trim();
            if (string.IsNullOrEmpty(pattern))
            {
                continue;
            }

            if (pattern.EndsWith('*'))
            {
                if (value.StartsWith(pattern[..^1], StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
            else if (string.Equals(value, pattern, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Liste alanlarını temizler (boş satırları atar, kırpar).</summary>
    public void Normalize()
    {
        IgnoredUsers = Clean(IgnoredUsers);
        IgnoredSourceAddresses = Clean(IgnoredSourceAddresses);
    }

    private static List<string> Clean(List<string>? values)
        => values is null
            ? new List<string>()
            : values.Where(v => !string.IsNullOrWhiteSpace(v))
                    .Select(v => v.Trim())
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
}
