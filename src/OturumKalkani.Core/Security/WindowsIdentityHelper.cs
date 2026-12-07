using System.Runtime.InteropServices;

namespace OturumKalkani.Core.Security;

/// <summary>
/// Windows kimlik bilgisi işlemleri için yardımcılar (yetki denetimi, kurulum kimliği...).
/// </summary>
public static class WindowsIdentityHelper
{
    /// <summary>Mevcut süreç yönetici (elevated) olarak mı çalışıyor?</summary>
    public static bool IsElevated()
    {
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        try
        {
            using var identity = System.Security.Principal.WindowsIdentity.GetCurrent();
            var principal = new System.Security.Principal.WindowsPrincipal(identity);
            return principal.IsInRole(System.Security.Principal.WindowsBuiltInRole.Administrator);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Etkin kullanıcının "DOMAIN\kullanici" biçimindeki adı.</summary>
    public static string CurrentUserName()
    {
        try
        {
            return System.Security.Principal.WindowsIdentity.GetCurrent().Name;
        }
        catch
        {
            return Environment.UserName;
        }
    }

    /// <summary>
    /// Verilen hesap, çalışan sürecin kendi hesabı mı? (Servis için <c>NT AUTHORITY\SYSTEM</c>.)
    /// "SYSTEM", "DESKTOP-ABC$" ve "NT AUTHORITY\SYSTEM" biçimleri eşdeğer sayılır.
    /// </summary>
    public static bool IsSameAccount(string? accountName)
    {
        if (string.IsNullOrWhiteSpace(accountName))
        {
            return false;
        }

        var current = Normalize(CurrentUserName());
        var other = Normalize(accountName);
        return current.Length > 0 && current == other;
    }

    private static string Normalize(string name)
    {
        var value = name.Trim();
        if (value.EndsWith('$'))
        {
            value = value[..^1];
        }

        var slash = value.LastIndexOf('\\');
        if (slash >= 0)
        {
            value = value[(slash + 1)..];
        }

        if (value.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase))
        {
            return "system";
        }

        return value.ToLowerInvariant();
    }

    /// <summary>Süreç oturum kimliği (Session 0 = servis oturumu).</summary>
    public static int CurrentSessionId()
    {
        try
        {
            return System.Diagnostics.Process.GetCurrentProcess().SessionId;
        }
        catch
        {
            return -1;
        }
    }

    /// <summary>Süreç Session 0'da (izole servis oturumu) mı çalışıyor?</summary>
    public static bool IsSessionZero => CurrentSessionId() == 0;

    /// <summary>
    /// Kullanıcının etkileşimli masaüstü oturumu var mı? (Kilitli ekran da "var" sayılır.)
    /// Sadece bilgi amaçlıdır; fotoğraf çekimi servis oturumundan yapıldığı için buna bağlı değildir.
    /// </summary>
    public static bool IsUserDesktopAvailable()
    {
        try
        {
            // WTS_INFO_CLASS.WTSConnectState (8): bağlantı durumunu döndürür.
            // 0 = WTSActive (masaüstü oturumu açık), diğer değerler bağlı/ayrılmış demektir.
            const int WtsConnectState = 8;
            const int WtsActive = 0;

            if (!WTSQuerySessionInformation(IntPtr.Zero, -1, WtsConnectState, out var buffer, out _))
            {
                return false;
            }

            try
            {
                return buffer != IntPtr.Zero && Marshal.ReadInt32(buffer) == WtsActive;
            }
            finally
            {
                if (buffer != IntPtr.Zero)
                {
                    WTSFreeMemory(buffer);
                }
            }
        }
        catch
        {
            return true;
        }
    }

    [DllImport("wtsapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);
}
