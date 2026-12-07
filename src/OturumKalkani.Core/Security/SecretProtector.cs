using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace OturumKalkani.Core.Security;

/// <summary>
/// Windows Data Protection API (DPAPI) sarmalayıcısı.
/// SMTP şifresi ve API tokenları diskte düz metin durmasın diye
/// "LocalMachine" kapsamında şifrelenir; böylece hem servis (SYSTEM) hem de
/// arayüz (kullanıcı) aynı değeri okuyabilir.
/// </summary>
public static class SecretProtector
{
    /// <summary>Şifreli değerlerin başına eklenen işaret.</summary>
    public const string Prefix = "dpapi:";

    private const int CryptProtectUiForbidden = 0x1;

    /// <summary>Metni şifreler. Zaten şifreliyse olduğu gibi döner.</summary>
    public static string Protect(string? plainText)
    {
        if (string.IsNullOrEmpty(plainText))
        {
            return string.Empty;
        }

        if (plainText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return plainText;
        }

        if (!OperatingSystem.IsWindows())
        {
            return plainText;
        }

        try
        {
            var data = Encoding.UTF8.GetBytes(plainText);
            var encrypted = ProtectedData.Protect(data, optionalEntropy: null, DataProtectionScope.LocalMachine);
            return Prefix + Convert.ToBase64String(encrypted);
        }
        catch (CryptographicException)
        {
            // Şifreleme yapılamıyorsa veri kaybı yaşatmamak için düz metne geri dönülür.
            return plainText;
        }
    }

    /// <summary>Şifreli metni çözer. Düz metinse olduğu gibi döner (geriye dönük uyumluluk).</summary>
    public static string Unprotect(string? storedText)
    {
        if (string.IsNullOrEmpty(storedText))
        {
            return string.Empty;
        }

        if (!storedText.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return storedText;
        }

        if (!OperatingSystem.IsWindows())
        {
            return string.Empty;
        }

        try
        {
            var encrypted = Convert.FromBase64String(storedText[Prefix.Length..]);
            var data = ProtectedData.Unprotect(encrypted, optionalEntropy: null, DataProtectionScope.LocalMachine);
            return Encoding.UTF8.GetString(data);
        }
        catch (Exception ex) when (ex is CryptographicException or FormatException)
        {
            // Anahtar değişmiş ya da dosya başka makineden kopyalanmış olabilir.
            return string.Empty;
        }
    }

    /// <summary>Değeri maskeler: "abcd...wxyz" biçiminde gösterim döner.</summary>
    public static string Mask(string? value)
    {
        if (string.IsNullOrEmpty(value))
        {
            return string.Empty;
        }

        return value.Length <= 8 ? new string('•', value.Length) : $"{value[..4]}…{value[^4..]}";
    }
}
