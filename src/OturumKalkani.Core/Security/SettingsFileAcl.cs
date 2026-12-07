using System.Security.AccessControl;
using System.Security.Principal;

namespace OturumKalkani.Core.Security;

/// <summary>
/// Ayar dosyasının erişim denetim listesini (ACL) yalnızca SYSTEM ve Administrators ile
/// sınırlamak için yardımcı. Yalnızca yükseltilmiş süreçlerde uygulanır; aksi hâlde sessizce
/// atlanır (standart kullanıcı kendi dosyasının DACL'ini değiştiremez).
/// </summary>
public static class SettingsFileAcl
{
    /// <summary>Dosya ACL'ini kısıtlar. Başarılıysa <c>true</c>; aksi hâlde <c>false</c>.</summary>
    public static bool TryRestrictToSystemAndAdministrators(string path)
    {
        if (!OperatingSystem.IsWindows() || !File.Exists(path))
        {
            return false;
        }

        // Yalnızca yönetici (veya SYSTEM) uygulayabilir; değilse hiç dokunmayız.
        if (!WindowsIdentityHelper.IsElevated())
        {
            return false;
        }

        try
        {
            var info = new FileInfo(path);
            var security = info.GetAccessControl();

            // Devralmayı kapat, mevcut kuralları koru, sonra yalnızca SYSTEM + Admins ekle.
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));
            security.AddAccessRule(new FileSystemAccessRule(
                new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null),
                FileSystemRights.FullControl,
                AccessControlType.Allow));

            info.SetAccessControl(security);
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or PrivilegeNotHeldException or IOException)
        {
            return false;
        }
    }
}
