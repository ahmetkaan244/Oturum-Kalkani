using System.ServiceProcess;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.ServiceControl;
using OturumKalkani.Service.Capture;
using OturumKalkani.Service.Hosting;
using OturumKalkani.Service.Monitoring;

namespace OturumKalkani.Service;

/// <summary>
/// Servis giriş noktası.
/// <para>
/// <b>Üç çalışma modu:</b>
/// <list type="number">
///   <item><description><c>install</c> / <c>uninstall</c> / <c>status</c> — komut satırı yönetimi (yönetici gerekir).</description></item>
///   <item><description><c>--console</c> — konsolda servis gibi çalışır (geliştirme/teşhis için).</description></item>
///   <item><description>Argümansız — SCM tarafından başlatılan gerçek Windows Servisi.</description></item>
/// </list>
/// </para>
/// </summary>
public static class Program
{
    /// <summary>Servis dosyalarının bulunduğu klasör.</summary>
    public static string BaseDirectory => AppContext.BaseDirectory;

    public static int Main(string[] args)
    {
        var isConsole = args.Any(a => a.Equals("--console", StringComparison.OrdinalIgnoreCase) || a.Equals("-c", StringComparison.OrdinalIgnoreCase));
        var first = args.FirstOrDefault()?.ToLowerInvariant();

        try
        {
            switch (first)
            {
                case "install":
                    return RunInstall(args.Skip(1).ToArray());
                case "uninstall":
                case "remove":
                    return RunUninstall();
                case "status":
                    return RunStatus();
            }

            var builder = CreateHostBuilder(args, isConsole);
            var host = builder.Build();

            if (!isConsole && !Microsoft.Extensions.Hosting.WindowsServices.WindowsServiceHelpers.IsWindowsService())
            {
                Console.WriteLine("Oturum Kalkanı bir Windows servisidir.");
                Console.WriteLine("Konsolda çalıştırmak için:  OturumKalkani.Service.exe --console");
                Console.WriteLine("Kurmak için (yönetici):    OturumKalkani.Service.exe install");
                return 0;
            }

            host.Run();
            return 0;
        }
        catch (Exception ex)
        {
            WriteFatal(ex, isConsole);
            return 1;
        }
    }

    /// <summary>Servis barındırıcısını yapılandırır.</summary>
    public static IHostBuilder CreateHostBuilder(string[] args, bool isConsole)
    {
        // Paylaşılan ayar dosyası: %ProgramData%\OturumKalkani\appsettings.json
        var settingsPath = AppConstants.SettingsFilePath;
        if (!File.Exists(settingsPath))
        {
            SettingsManager.Save(SettingsManager.CreateDefaults(), settingsPath);
        }

        var configuration = SettingsManager.BuildReloadableConfiguration(settingsPath);

        var builder = Host.CreateDefaultBuilder(args)
            .UseContentRoot(BaseDirectory)
            .ConfigureAppConfiguration(config =>
            {
                config.Sources.Clear();
                config.AddConfiguration(configuration);
            })
            .ConfigureLogging(logging =>
            {
                logging.ClearProviders();
                logging.AddSimpleConsole(options =>
                {
                    options.SingleLine = true;
                    options.TimestampFormat = "HH:mm:ss ";
                });
                logging.SetMinimumLevel(LogLevel.Information);
            })
            .ConfigureServices((context, services) =>
            {
                services.AddSingleton<FileLogger>(_ => new FileLogger(AppConstants.LogFilePath, alsoConsole: isConsole));
                services.AddSingleton<SecurityLogMonitor>();
                services.AddSingleton<FailedLoginCounter>();
                services.AddSingleton<ICameraCaptureService, CameraCaptureService>();
                services.AddOturumKalkaniNotifications();
                services.AddSingleton<IntrusionCaptureHandler>();
                services.AddHostedService<OturumKalkaniService>();

                // IOptionsMonitor<AppSettings>: dosya değişince servis yeniden başlamadan güncellenir.
                services.Configure<AppSettings>(context.Configuration.GetSection(AppSettings.SectionName));
            });

        if (!isConsole)
        {
            builder.UseWindowsService(options => options.ServiceName = AppConstants.ServiceName);
        }

        return builder;
    }

    // ------------------------------------------------------------------ komut satırı

    private static int RunInstall(string[] extraArgs)
    {
        Console.WriteLine("Oturum Kalkanı Güvenlik Servisi kuruluyor...");

        if (!Core.Security.WindowsIdentityHelper.IsElevated())
        {
            Console.Error.WriteLine("HATA: Kurulum için yönetici izni gerekir. Komut istemini 'Yönetici olarak çalıştır' ile açın.");
            return 2;
        }

        var exePath = ResolveServiceExecutable(extraArgs);
        if (exePath is null)
        {
            Console.Error.WriteLine("HATA: Servis çalıştırılabilir dosyası bulunamadı. Önce 'dotnet publish' çalıştırın.");
            return 3;
        }

        // Ayar dosyası ve kayıt klasörünü hazırla.
        var settings = SettingsManager.LoadOrCreate();
        Directory.CreateDirectory(settings.CaptureDirectory);
        Directory.CreateDirectory(Path.GetDirectoryName(AppConstants.LogFilePath)!);

        // Zaten kuruluysa kaldır.
        if (ServiceControlHelper.IsInstalled())
        {
            Console.WriteLine("Servis zaten kurulu; yeniden kuruluyor.");
            ServiceControlHelper.StopService();
            var remove = ServiceControlHelper.RunSc($"delete \"{AppConstants.ServiceName}\"");
            Console.WriteLine(remove.Output);
            Thread.Sleep(1500);
        }

        var create = ServiceControlHelper.RunSc($"create \"{AppConstants.ServiceName}\" binPath= \"\\\"{exePath}\\\"\" start= auto obj= \"LocalSystem\"");
        Console.WriteLine(create.Output);
        if (create.ExitCode != 0)
        {
            Console.Error.WriteLine("HATA: Servis kaydı oluşturulamadı.");
            return 4;
        }

        ServiceControlHelper.ConfigureMetadata(AppConstants.ServiceName, AppConstants.ServiceDisplayName, AppConstants.ServiceDescription);

        // Servis çökmelerinde otomatik yeniden başlatma.
        ServiceControlHelper.RunSc($"failure \"{AppConstants.ServiceName}\" reset= 86400 actions= restart/5000/restart/15000/restart/60000");

        // 4625 olaylarının üretilmesi için başarısız oturum açma denetimi.
        var audit = ServiceControlHelper.EnableFailedLogonAuditing();
        Console.WriteLine(audit.Success
            ? "Başarısız oturum açma denetimi etkinleştirildi (auditpol)."
            : $"UYARI: Denetim ilkesi etkinleştirilemedi: {audit.Output}");

        var start = ServiceControlHelper.StartService();
        Console.WriteLine(start.Message);
        return start.Success ? 0 : 5;
    }

    private static int RunUninstall()
    {
        Console.WriteLine("Oturum Kalkanı Güvenlik Servisi kaldırılıyor...");

        if (!Core.Security.WindowsIdentityHelper.IsElevated())
        {
            Console.Error.WriteLine("HATA: Kaldırma için yönetici izni gerekir.");
            return 2;
        }

        if (!ServiceControlHelper.IsInstalled())
        {
            Console.WriteLine("Servis kurulu değil.");
            return 0;
        }

        ServiceControlHelper.StopService();
        var result = ServiceControlHelper.RunSc($"delete \"{AppConstants.ServiceName}\"");
        Console.WriteLine(result.Output);
        return result.ExitCode == 0 ? 0 : 4;
    }

    private static int RunStatus()
    {
        var state = ServiceControlHelper.GetState();
        Console.WriteLine($"Servis: {AppConstants.ServiceName} ({AppConstants.ServiceDisplayName})");
        Console.WriteLine($"Durum:  {state}");
        Console.WriteLine($"Ayar:   {AppConstants.SettingsFilePath}");
        Console.WriteLine($"Günlük: {AppConstants.LogFilePath}");
        return 0;
    }

    private static string? ResolveServiceExecutable(string[] extraArgs)
    {
        // İsteğe bağlı: install <yol>
        if (extraArgs.Length > 0 && File.Exists(extraArgs[0]))
        {
            return Path.GetFullPath(extraArgs[0]);
        }

        var current = Path.Combine(BaseDirectory, "OturumKalkani.Service.exe");
        return File.Exists(current) ? current : null;
    }

    private static void WriteFatal(Exception ex, bool isConsole)
    {
        try
        {
            var logger = new FileLogger(AppConstants.LogFilePath, alsoConsole: isConsole);
            logger.Error("Servis başlatılamadı (önemli hata).", ex);
        }
        catch
        {
            // Günlük yazılamıyorsa yapacak bir şey yok.
        }

        if (isConsole)
        {
            Console.Error.WriteLine(ex);
        }
    }
}
