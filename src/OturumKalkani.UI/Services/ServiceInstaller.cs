using System.Diagnostics;
using System.IO;
using OturumKalkani.Core.Security;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.ServiceControl;

namespace OturumKalkani.UI.Services;

/// <summary>
/// Arayüzden yapılan servis kurulum/kaldırma işlemleri.
/// <para>
/// <c>sc create</c> / <c>sc delete</c> / <c>auditpol</c> komutlarını sırayla çalıştırır ve
/// her adımın sonucunu <see cref="IProgress{T}"/> ile bildirir. Servis dosyalarını
/// <c>%ProgramFiles%\OturumKalkani\Service</c> altına kopyalar.
/// </para>
/// </summary>
public static class ServiceInstaller
{
    /// <summary>Servisin kurulu olması gereken klasör.</summary>
    public static string InstallDirectory => AppConstants.DefaultServiceInstallDirectory;

    /// <summary>
    /// Servis yürütülebilir dosyasını bulur: önce kurulu yol, sonra yayımlanmış klasörler,
    /// en son arayüzün yanındaki / depodaki derleme çıktısı.
    /// </summary>
    public static string? FindServiceExecutable()
    {
        var candidates = new List<string>
        {
            Path.Combine(InstallDirectory, "OturumKalkani.Service.exe"),
            Path.Combine(AppContext.BaseDirectory, "OturumKalkani.Service.exe"),
            Path.Combine(AppContext.BaseDirectory, "Service", "OturumKalkani.Service.exe"),
            Path.Combine(AppContext.BaseDirectory, "..", "OturumKalkani.Service", "OturumKalkani.Service.exe")
        };

        // Geliştirme kolaylığı: depodaki src/ altındaki derleme çıktıları.
        var repoRoot = FindRepositoryRoot(AppContext.BaseDirectory);
        if (repoRoot is not null)
        {
            candidates.Add(Path.Combine(repoRoot, "publish", "service", "OturumKalkani.Service.exe"));
            candidates.Add(Path.Combine(repoRoot, "src", "OturumKalkani.Service", "bin", "Release", "net8.0-windows", "win-x64", "OturumKalkani.Service.exe"));
            candidates.Add(Path.Combine(repoRoot, "src", "OturumKalkani.Service", "bin", "Debug", "net8.0-windows", "win-x64", "OturumKalkani.Service.exe"));
            candidates.Add(Path.Combine(repoRoot, "src", "OturumKalkani.Service", "bin", "Release", "net8.0-windows", "OturumKalkani.Service.exe"));
            candidates.Add(Path.Combine(repoRoot, "src", "OturumKalkani.Service", "bin", "Debug", "net8.0-windows", "OturumKalkani.Service.exe"));
        }

        foreach (var candidate in candidates)
        {
            try
            {
                var full = Path.GetFullPath(candidate);
                if (File.Exists(full))
                {
                    return full;
                }
            }
            catch
            {
                // Geçersiz yol; sonrakine geç.
            }
        }

        return null;
    }

    private static string? FindRepositoryRoot(string startDirectory)
    {
        try
        {
            var directory = new DirectoryInfo(startDirectory);
            for (var i = 0; i < 8 && directory is not null; i++)
            {
                if (File.Exists(Path.Combine(directory.FullName, "OturumKalkani.sln")))
                {
                    return directory.FullName;
                }

                directory = directory.Parent;
            }
        }
        catch
        {
            // Yoksay.
        }

        return null;
    }

    /// <summary>Servisi kurar, auditpol ile denetimi açar ve başlatır.</summary>
    public static async Task<(bool Success, string Message)> InstallAndStartAsync(string sourceExecutable, IProgress<string>? progress = null)
    {
        return await Task.Run(() =>
        {
            var log = new List<string>();

            void Report(string message)
            {
                log.Add(message);
                progress?.Report(message);
            }

            try
            {
                if (!WindowsIdentityHelper.IsElevated())
                {
                    return (false, "Bu işlem için yönetici izni gerekir.");
                }

                // 1) Varsa eski servisi durdur ve kaydını sil; aksi halde çalışan servis
                //    dosyaları kilitleyip kopyalamayı "dosya kullanımda" hatasıyla düşürür.
                if (ServiceControlHelper.IsInstalled())
                {
                    Report("Eski servis kaydı temizleniyor…");
                    ServiceControlHelper.StopService();
                    ServiceControlHelper.RunSc($"delete \"{AppConstants.ServiceName}\"");
                    WaitForServiceDeletion();
                }

                // 2) Dosyaları kurulum klasörüne kopyala. Klasör bir önceki kurulumdan kalmış
                //    olabilir ve kilitli dosyalar içerebilir; önce eski klasörü silmeyi dene.
                Report("Servis dosyaları kopyalanıyor…");
                var sourceDirectory = Path.GetDirectoryName(sourceExecutable)!;

                // Kaynak, kurulum klasörünün kendisi olabilir (dosya orada bulundu). Bu durumda
                // önce klasörü silmek kaynağı da siler; kopyalama doğrudan hedefe yapılır.
                var sourceIsInstallDirectory = string.Equals(
                    Path.GetFullPath(sourceDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    Path.GetFullPath(InstallDirectory).TrimEnd(Path.DirectorySeparatorChar),
                    StringComparison.OrdinalIgnoreCase);

                if (!sourceIsInstallDirectory)
                {
                    DeleteInstallDirectoryIfPossible();
                }

                Directory.CreateDirectory(InstallDirectory);

                var skipped = new List<string>();
                foreach (var file in Directory.GetFiles(sourceDirectory, "*", SearchOption.AllDirectories))
                {
                    var relative = Path.GetRelativePath(sourceDirectory, file);
                    var target = Path.Combine(InstallDirectory, relative);
                    Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                    if (sourceIsInstallDirectory)
                    {
                        continue;
                    }

                    if (!TryCopy(file, target))
                    {
                        skipped.Add(relative);
                    }
                }

                var serviceExe = Path.Combine(InstallDirectory, "OturumKalkani.Service.exe");
                if (!File.Exists(serviceExe))
                {
                    var detail = skipped.Count == 0
                        ? $"Kaynak klasör boş görünüyor: {sourceDirectory}"
                        : "Kilitli dosyalar: " + string.Join(", ", skipped.Take(5));
                    return (false, "Servis dosyaları kopyalanamadı.\n" + detail);
                }

                Report(skipped.Count == 0
                    ? $"Dosyalar kopyalandı: {InstallDirectory}"
                    : $"Dosyalar kopyalandı: {InstallDirectory} ({skipped.Count} kilitli dosya atlandı)");

                // 3) Servis kaydı.
                Report("Servis kaydı oluşturuluyor…");
                var create = ServiceControlHelper.RunSc(
                    $"create \"{AppConstants.ServiceName}\" binPath= \"\\\"{serviceExe}\\\"\" start= auto obj= \"LocalSystem\"");
                if (create.ExitCode != 0)
                {
                    return (false, $"Servis kaydı oluşturulamadı:\n{create.Output}");
                }

                ServiceControlHelper.ConfigureMetadata(AppConstants.ServiceName, AppConstants.ServiceDisplayName, AppConstants.ServiceDescription);
                ServiceControlHelper.RunSc($"failure \"{AppConstants.ServiceName}\" reset= 86400 actions= restart/5000/restart/15000/restart/60000");
                Report("Görünen ad ayarlandı: " + AppConstants.ServiceDisplayName);

                // 4) Denetim ilkesi.
                Report("Başarısız oturum açma denetimi etkinleştiriliyor (auditpol)…");
                var audit = ServiceControlHelper.EnableFailedLogonAuditing();
                Report(audit.Success
                    ? "auditpol: başarısız oturum açma denetimi etkin."
                    : $"auditpol uyarısı: {audit.Output}");

                // 5) Ayar dosyası ve kayıt klasörü.
                var settings = SettingsManager.LoadOrCreate();
                Directory.CreateDirectory(settings.CaptureDirectory);
                Directory.CreateDirectory(Path.GetDirectoryName(AppConstants.LogFilePath)!);

                // 6) Başlat.
                Report("Servis başlatılıyor…");
                var start = ServiceControlHelper.StartService();
                Report(start.Message);

                return start.Success
                    ? (true, "Servis kuruldu ve başlatıldı.\n\n" + string.Join("\n", log))
                    : (false, "Servis kuruldu ancak başlatılamadı.\n\n" + string.Join("\n", log));
            }
            catch (UnauthorizedAccessException ex)
            {
                return (false, $"Erişim reddedildi: {ex.Message}\nYönetici olarak çalıştırın.");
            }
            catch (Exception ex)
            {
                return (false, $"Kurulum sırasında hata: {ex.Message}");
            }
        });
    }

    /// <summary>
    /// Servis kaydı silinip süreç tamamen kapanana kadar bekler; dosya kilitleri bu sayede kalkar.
    /// </summary>
    private static void WaitForServiceDeletion()
    {
        var deadline = DateTime.UtcNow.AddSeconds(15);
        while (DateTime.UtcNow < deadline)
        {
            if (!ServiceControlHelper.IsInstalled())
            {
                break;
            }

            Thread.Sleep(300);
        }

        // Servis süreci (exe) kapanana kadar kısa süre daha bekle.
        for (var i = 0; i < 20; i++)
        {
            if (Process.GetProcessesByName("OturumKalkani.Service").Length == 0)
            {
                break;
            }

            Thread.Sleep(250);
        }
    }

    /// <summary>
    /// Eski kurulum klasörünü siler. Kilitli dosya varsa silinemeyen kalır; bu bir sorun değil,
    /// kopyalama sırasında o dosyalar atlanır ve yeni kurulum yine tamamlanır.
    /// </summary>
    private static void DeleteInstallDirectoryIfPossible()
    {
        if (!Directory.Exists(InstallDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(InstallDirectory, recursive: true);
        }
        catch (Exception)
        {
            // Klasör kilitli: tek tek silmeyi dene, kalanları kopyalama sırasında atlarız.
            foreach (var file in Directory.GetFiles(InstallDirectory, "*", SearchOption.AllDirectories))
            {
                try
                {
                    File.Delete(file);
                }
                catch (Exception)
                {
                    // Kilitli dosya; yoksay.
                }
            }
        }
    }

    /// <summary>
    /// Dosyayı kopyalar; dosya kilitliyse kısa süre yeniden dener, olmazsa <c>false</c> döner.
    /// Kurulum tek bir kilitli dosya yüzünden düşmez.
    /// </summary>
    private static bool TryCopy(string source, string target)
    {
        for (var attempt = 0; attempt < 4; attempt++)
        {
            try
            {
                File.Copy(source, target, overwrite: true);
                return true;
            }
            catch (IOException) when (attempt < 3)
            {
                Thread.Sleep(300);
            }
            catch (UnauthorizedAccessException) when (attempt < 3)
            {
                Thread.Sleep(300);
            }
            catch (Exception)
            {
                return false;
            }
        }

        return false;
    }

    /// <summary>Servisi durdurup kaydını siler (dosya ve fotoğraflar korunur).</summary>
    public static async Task<(bool Success, string Message)> UninstallAsync()
    {
        return await Task.Run(() =>
        {
            try
            {
                if (!WindowsIdentityHelper.IsElevated())
                {
                    return (false, "Bu işlem için yönetici izni gerekir.");
                }

                if (!ServiceControlHelper.IsInstalled())
                {
                    return (true, "Servis zaten kurulu değil.");
                }

                var stop = ServiceControlHelper.StopService();
                var delete = ServiceControlHelper.RunSc($"delete \"{AppConstants.ServiceName}\"");

                return delete.ExitCode == 0
                    ? (true, $"Servis kaldırıldı.\n{stop.Message}\n\nAyar dosyası ve fotoğraflar korundu:\n{AppConstants.ProgramDataDirectory}")
                    : (false, $"Servis kaydı silinemedi:\n{delete.Output}");
            }
            catch (Exception ex)
            {
                return (false, $"Kaldırma sırasında hata: {ex.Message}");
            }
        });
    }

    /// <summary>Uygulamayı yönetici olarak yeniden başlatır.</summary>
    public static bool RestartElevated()
    {
        try
        {
            var processPath = Environment.ProcessPath;
            if (string.IsNullOrEmpty(processPath))
            {
                return false;
            }

            var startInfo = new ProcessStartInfo
            {
                FileName = processPath,
                UseShellExecute = true,
                Verb = "runas",
                WorkingDirectory = AppContext.BaseDirectory,
                Arguments = "--elevated"
            };

            Process.Start(startInfo);
            return true;
        }
        catch (Exception)
        {
            // Kullanıcı UAC penceresini reddetti.
            return false;
        }
    }
}
