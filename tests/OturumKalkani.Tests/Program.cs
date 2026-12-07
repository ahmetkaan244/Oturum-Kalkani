using System.Net;
using System.Net.Http;
using System.Text;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Monitoring;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.Notifications.Channels;
using OturumKalkani.Core.Security;
using OturumKalkani.Core.ServiceControl;
using OturumKalkani.Service.Capture;
using OturumKalkani.Service.Monitoring;

namespace OturumKalkani.Tests;

/// <summary>
/// Harici test çerçevesi gerektirmeyen, uygulamanın iş mantığını uçtan uca çalıştıran
/// basit doğrulama konsolu. Donanım/ağ gerektiren yollar (gerçek kamera, gerçek SMTP)
/// sahte (fake) uygulamalarla sınanır.
/// </summary>
public static class Program
{
    private static int _passed;
    private static int _failed;
    private static readonly List<string> Failures = new();

    public static async Task<int> Main()
    {
        Console.OutputEncoding = Encoding.UTF8;

        TestSecretProtector();
        TestNotificationContextRender();
        TestAppSettingsClamps();
        TestMonitoringSettings();
        TestHealthStatusStore();
        TestSettingsManager();
        TestFailedLoginCounter();
        await TestNotificationDispatcherAsync();
        await TestTelegramChannelAsync();
        await TestIntrusionCaptureHandlerAsync();
        TestCameraEnumerator();
        TestWindowsIdentity();
        TestServiceControl();
        TestSecurityLogMonitor();
        TestFileLogger();
        TestServiceHost();

        Console.WriteLine();
        Console.WriteLine($"SONUÇ: {_passed} geçti, {_failed} başarısız.");
        if (_failed > 0)
        {
            Console.WriteLine("Başarısız testler:");
            foreach (var failure in Failures)
            {
                Console.WriteLine("  - " + failure);
            }
        }

        return _failed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ yardımcılar

    private static void Check(string name, bool condition, string? detail = null)
    {
        if (condition)
        {
            _passed++;
            Console.WriteLine($"  ✓ {name}");
        }
        else
        {
            _failed++;
            Failures.Add(name + (detail is null ? string.Empty : $" — {detail}"));
            Console.WriteLine($"  ✗ {name}{(detail is null ? string.Empty : " — " + detail)}");
        }
    }

    private static void Section(string title) => Console.WriteLine($"\n[{title}]");

    private static string TempDir()
    {
        var path = Path.Combine(Path.GetTempPath(), "OturumKalkaniTests", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        return path;
    }

    // ------------------------------------------------------------------ testler

    private static void TestSecretProtector()
    {
        Section("SecretProtector");
        if (!OperatingSystem.IsWindows())
        {
            Check("Windows dışı: düz metin korunur", SecretProtector.Protect("abc") == "abc");
            return;
        }

        var protectedText = SecretProtector.Protect("sifre123");
        Check("Protect DPAPI önekini ekler", protectedText.StartsWith(SecretProtector.Prefix, StringComparison.Ordinal));
        Check("Protect/Unprotect gidiş-dönüş", SecretProtector.Unprotect(protectedText) == "sifre123", SecretProtector.Unprotect(protectedText));
        Check("Protect idempotent", SecretProtector.Protect(protectedText) == protectedText);
        Check("Unprotect düz metni olduğu gibi döndürür", SecretProtector.Unprotect("duz") == "duz");
        Check("Boş değer boş döner", SecretProtector.Protect("") == "" && SecretProtector.Unprotect(null) == "");
        Check("Mask kısa değeri gizler", SecretProtector.Mask("abcd") == "••••");
        Check("Mask uzun değeri kısaltır", SecretProtector.Mask("abcdefghijkl") == "abcd…ijkl", SecretProtector.Mask("abcdefghijkl"));
    }

    private static void TestNotificationContextRender()
    {
        Section("NotificationContext.Render");
        var context = new NotificationContext
        {
            AttemptCount = 5,
            OccurredAt = new DateTimeOffset(2026, 12, 7, 13, 45, 30, TimeSpan.Zero),
            UserName = "ali",
            MachineName = "PC1",
            CameraName = "Kamera 0"
        };

        var rendered = context.Render("{sayi}|{kullanici}|{makine}|{kamera}");
        Check("Şablon değişkenleri doldurulur", rendered == "5|ali|PC1|Kamera 0", rendered);

        var defaultText = new NotificationContext { AttemptCount = 2 }.Render(null);
        Check("Boş şablon varsayılan metni üretir", defaultText.Contains("2 hatalı giriş", StringComparison.Ordinal), defaultText);

        var noUser = new NotificationContext { AttemptCount = 1 }.Render("{kullanici}/{kamera}");
        Check("Boş kullanıcı/kamera yer tutucu alır", noUser == "bilinmiyor/-", noUser);
    }

    private static void TestAppSettingsClamps()
    {
        Section("AppSettings hesaplanmış sınırlar");
        var settings = new AppSettings
        {
            Camera = new CameraSettings { WarmupMs = -500 },
            Trigger = new TriggerSettings { FailedLoginThreshold = 0 }
        };

        Check("CameraWarmupMs negatifi 0'a sınırlar", settings.CameraWarmupMs == 0, settings.CameraWarmupMs.ToString());
        Check("FailedLoginThreshold en az 1", settings.FailedLoginThreshold == 1, settings.FailedLoginThreshold.ToString());

        settings.Camera.WarmupMs = 99_999;
        settings.Trigger.FailedLoginThreshold = 999;
        Check("CameraWarmupMs üst sınır 30000", settings.CameraWarmupMs == 30_000);
        Check("FailedLoginThreshold üst sınır 100", settings.FailedLoginThreshold == 100);

        settings.Camera.BurstCount = 0;
        settings.Camera.BurstIntervalMs = 99_999;
        settings.RetentionDays = -5;
        Check("Seri çekim sayısı en az 1", settings.EffectiveBurstCount == 1, settings.EffectiveBurstCount.ToString());
        Check("Seri çekim aralığı üst sınır 5000", settings.EffectiveBurstIntervalMs == 5_000);
        Check("Saklama süresi negatifi 0'a çeker", settings.EffectiveRetentionDays == 0);
    }

    private static void TestMonitoringSettings()
    {
        Section("MonitoringSettings");
        var settings = new MonitoringSettings();
        var ids = settings.FailureEventIds;
        Check("4625 her zaman sayılır", ids.Contains(4625));
        Check("4771 varsayılan açık", ids.Contains(4771));
        Check("4740 varsayılan açık", ids.Contains(4740));
        Check("4648 varsayılan kapalı", !ids.Contains(4648));

        settings.IncludeKerberosFailures = false;
        settings.IncludeAccountLockouts = false;
        settings.IncludeExplicitCredentialLogons = true;
        Check("Ayarlar olay kimliklerini değiştirir",
            !settings.FailureEventIds.Contains(4771) &&
            !settings.FailureEventIds.Contains(4740) &&
            settings.FailureEventIds.Contains(4648));

        settings.IgnoredUsers = new List<string> { "svc_backup", "Svc_*" };
        settings.IgnoredSourceAddresses = new List<string> { "10.0.*", "127.0.0.1" };
        Check("Tam eşleşen kullanıcı yok sayılır", settings.IsIgnored("svc_backup", null));
        Check("Büyük/küçük harf duyarsız", settings.IsIgnored("SVC_BACKUP", null));
        Check("Joker kullanıcı yok sayılır", settings.IsIgnored("svc_test", null));
        Check("Joker IP yok sayılır", settings.IsIgnored(null, "10.0.5.7"));
        Check("Listede olmayan yok sayılmaz", !settings.IsIgnored("admin", "192.168.1.1"));

        settings.IgnoredUsers.Add("  ");
        settings.IgnoredUsers.Add(" temiz ");
        settings.Normalize();
        Check("Normalize boş/boşluklu değerleri temizler",
            !settings.IgnoredUsers.Any(string.IsNullOrWhiteSpace) && settings.IgnoredUsers.Contains("temiz"));

        var query = OturumKalkani.Service.Monitoring.SecurityLogMonitor.BuildQuery(new MonitoringSettings());
        Check("XPath başarısız kimliklerini içerir", query.Contains("EventID=4625", StringComparison.Ordinal) && query.Contains("EventID=4771", StringComparison.Ordinal));
        Check("XPath başarılı girişi içerir", query.Contains("EventID=4624", StringComparison.Ordinal));
    }

    private static void TestHealthStatusStore()
    {
        Section("HealthStatusStore");
        var dir = TempDir();
        var path = Path.Combine(dir, "health.json");

        Check("Dosya yokken null", HealthStatusStore.Read(path) is null);
        var status = new HealthStatus { IsWatching = true, LastError = null, FailedEventCount = 4 };
        Check("Yazma başarılı", HealthStatusStore.TryWrite(path, status));
        var read = HealthStatusStore.Read(path);
        Check("Okunan durum eşleşir", read is not null && read.IsWatching && read.FailedEventCount == 4);
        Check("Özet metni izlemeyi bildirir", read!.Summary.Contains("etkin", StringComparison.Ordinal), read.Summary);

        var stopped = new HealthStatus { IsWatching = false, LastError = "erişim yok" };
        HealthStatusStore.TryWrite(path, stopped);
        var readStopped = HealthStatusStore.Read(path);
        Check("Duran izleme özeti hatayı gösterir", readStopped is not null && readStopped.Summary.Contains("DURDU", StringComparison.Ordinal));

        File.WriteAllText(path, "{bozuk");
        Check("Bozuk dosya null döner", HealthStatusStore.Read(path) is null);
        try { Directory.Delete(dir, recursive: true); } catch { /* yoksay */ }
    }

    private static void TestSettingsManager()
    {
        Section("SettingsManager");
        var dir = TempDir();
        var path = Path.Combine(dir, "appsettings.json");

        var loaded = SettingsManager.LoadOrCreate(path);
        Check("Dosya yoksa varsayılan oluşturulur", File.Exists(path));
        Check("Varsayılan eşik 2", loaded.FailedLoginThreshold == 2, loaded.FailedLoginThreshold.ToString());
        Check("Varsayılan kayıt klasörü atanır", !string.IsNullOrWhiteSpace(loaded.CaptureDirectory));

        loaded.Trigger.FailedLoginThreshold = 7;
        loaded.Camera.DeviceIndex = 2;
        loaded.Notifications.Email.Password = "gizli";
        loaded.Notifications.Telegram.BotToken = "123:abc";
        loaded.MaxStoredPhotos = 42;
        var customDir = Path.Combine(dir, "photos");
        loaded.CaptureDirectory = customDir;
        SettingsManager.Save(loaded, path);

        var raw = File.ReadAllText(path);
        Check("Şifre diskte DPAPI ile şifrelenir", raw.Contains(SecretProtector.Prefix, StringComparison.Ordinal));
        Check("Şifre düz metin olarak yazılmaz", !raw.Contains("\"gizli\"", StringComparison.Ordinal));

        var reloaded = SettingsManager.Load(path);
        Check("Eşik gidiş-dönüş", reloaded.FailedLoginThreshold == 7, reloaded.FailedLoginThreshold.ToString());
        Check("Kamera indeksi gidiş-dönüş", reloaded.Camera.DeviceIndex == 2, reloaded.Camera.DeviceIndex.ToString());
        Check("MaxStoredPhotos gidiş-dönüş", reloaded.MaxStoredPhotos == 42, reloaded.MaxStoredPhotos.ToString());
        Check("Kayıt klasörü gidiş-dönüş", reloaded.CaptureDirectory == customDir, reloaded.CaptureDirectory);
        Check("Şifreli şifre çözülebilir", SecretProtector.Unprotect(reloaded.Notifications.Email.Password) == "gizli");
        Check("Şifreli token çözülebilir", SecretProtector.Unprotect(reloaded.Notifications.Telegram.BotToken) == "123:abc");

        var config = SettingsManager.BuildReloadableConfiguration(path);
        Check("Yeniden yüklenebilir yapılandırma bölümü okur",
            config.GetSection(AppSettings.SectionName)["Trigger:FailedLoginThreshold"] == "7");

        // Bozuk dosya: yedek alınıp varsayılana dönülmeli.
        File.WriteAllText(path, "{ bu gecerli json degil ");
        var recovered = SettingsManager.LoadOrCreate(path);
        Check("Bozuk dosya varsayılana döner", recovered.FailedLoginThreshold == 2);
        Check("Bozuk dosyanın yedeği alınır", Directory.GetFiles(dir, "*.bak").Length == 1);

        try { Directory.Delete(dir, recursive: true); } catch { /* yoksay */ }
    }

    private static void TestFailedLoginCounter()
    {
        Section("FailedLoginCounter");
        var counter = new FailedLoginCounter();
        var events = new List<LoginFailureContext>();
        counter.ThresholdReached += (_, context) => events.Add(context);

        counter.RegisterFailure(new LoginFailureContext { UserName = "a" }, 3);
        Check("Eşik altında olay yok", events.Count == 0 && counter.Count == 1);

        counter.RegisterFailure(new LoginFailureContext { UserName = "a" }, 3);
        Check("İkinci denemede sayaç 2", counter.Count == 2);

        counter.RegisterFailure(new LoginFailureContext { UserName = "a" }, 3);
        Check("Eşikte olay tetiklenir", events.Count == 1);
        Check("Olay deneme sayısını taşır", events[0].AttemptCount == 3, events[0].AttemptCount.ToString());
        Check("Eşikten sonra sayaç sıfırlanır", counter.Count == 0);

        counter.RegisterFailure(new LoginFailureContext(), 2);
        counter.Reset();
        Check("Reset sayacı sıfırlar", counter.Count == 0);
    }

    private static async Task TestNotificationDispatcherAsync()
    {
        Section("NotificationDispatcher");
        var logger = new FileLogger(Path.Combine(TempDir(), "test.log"));
        var channel = new FakeChannel();
        var dispatcher = new NotificationDispatcher(new[] { channel }, logger);

        var disabledSettings = SettingsManager.CreateDefaults();
        var skip = await dispatcher.DispatchAsync(disabledSettings, new NotificationContext { AttemptCount = 3 });
        Check("Etkin kanal yoksa gönderim yapılmaz", skip.Count == 0 && channel.SendCount == 0);

        // REGRESYON: kanal ayarlarda etkinleştirildiğinde, DispatchAsync filtrelemeden önce
        // Configure çağırmalı ve gönderim yapılmalı (eski kod hiç göndermiyordu).
        var enabledSettings = SettingsManager.CreateDefaults();
        enabledSettings.Notifications.Telegram.Enabled = true;
        var results = await dispatcher.DispatchAsync(enabledSettings, new NotificationContext { AttemptCount = 3 });
        Check("DispatchAsync kanalı önce yapılandırır ve gönderir", channel.SendCount == 1, $"sendCount={channel.SendCount}");
        Check("Başarılı sonuç döner", results.Count == 1 && results[0].Success);

        Check("Configure sonrası AnyEnabled doğru", EnabledDispatcherIsTrue(enabledSettings, logger));

        // Hata fırlatan kanal uygulamayı düşürmemeli.
        var throwing = new ThrowingChannel();
        var throwingDispatcher = new NotificationDispatcher(new[] { throwing }, logger);
        var throwResults = await throwingDispatcher.DispatchAsync(enabledSettings, new NotificationContext());
        Check("Kanal hatası yakalanır ve sonuç döner", throwResults.Count == 1 && !throwResults[0].Success);
    }

    private static bool EnabledDispatcherIsTrue(AppSettings settings, FileLogger logger)
    {
        var dispatcher = new NotificationDispatcher(new[] { new FakeChannel() }, logger);
        dispatcher.Configure(settings);
        return dispatcher.AnyEnabled;
    }

    private static async Task TestTelegramChannelAsync()
    {
        Section("TelegramNotificationChannel");
        var logger = new FileLogger(Path.Combine(TempDir(), "tg.log"));

        var settings = SettingsManager.CreateDefaults();
        settings.Notifications.Telegram.Enabled = true;
        settings.Notifications.Telegram.BotToken = SecretProtector.Protect("123:test");
        settings.Notifications.Telegram.ChatId = "42";

        var okClient = new HttpClient(new StubHandler(HttpStatusCode.OK, "{\"ok\":true}"));
        var okChannel = new TelegramNotificationChannel(okClient, logger);
        okChannel.Configure(settings);
        Check("Token/chat doluysa kanal etkin", okChannel.IsEnabled);

        var okResult = await okChannel.SendAsync(new NotificationContext { AttemptCount = 2 });
        Check("200 yanıtı başarı sayılır", okResult.Success, okResult.Message);

        var errorClient = new HttpClient(new StubHandler(HttpStatusCode.Unauthorized,
            "{\"ok\":false,\"description\":\"Unauthorized\"}"));
        var errorChannel = new TelegramNotificationChannel(errorClient, logger);
        errorChannel.Configure(settings);
        var errorResult = await errorChannel.SendAsync(new NotificationContext { AttemptCount = 2 });
        Check("Hata yanıtı başarısız sayılır", !errorResult.Success);
        Check("Hata açıklaması mesaja eklenir", errorResult.Message?.Contains("Unauthorized", StringComparison.Ordinal) == true, errorResult.Message);

        var emptySettings = SettingsManager.CreateDefaults();
        var disabledChannel = new TelegramNotificationChannel(okClient, logger);
        disabledChannel.Configure(emptySettings);
        Check("Boş ayarda kanal pasif", !disabledChannel.IsEnabled);
    }

    private static async Task TestIntrusionCaptureHandlerAsync()
    {
        Section("IntrusionCaptureHandler");
        var dir = TempDir();
        var logger = new FileLogger(Path.Combine(dir, "capture.log"));
        var channel = new FakeChannel();
        var dispatcher = new NotificationDispatcher(new[] { channel }, logger);
        var camera = new FakeCamera(Path.Combine(dir, "foto.jpg"));
        File.WriteAllBytes(Path.Combine(dir, "foto.jpg"), new byte[] { 0x01 });

        var handler = new IntrusionCaptureHandler(camera, dispatcher, logger);

        var settings = SettingsManager.CreateDefaults();
        settings.CaptureDirectory = dir;
        settings.Trigger.CooldownSeconds = 60;
        settings.Notifications.Telegram.Enabled = true; // kanal ayarlarda etkin

        await handler.HandleAsync(settings, new LoginFailureContext { AttemptCount = 3 }, CancellationToken.None);
        Check("Fotoğraf çekilir", camera.CaptureCount == 1, $"capture={camera.CaptureCount}");
        Check("Bildirim gönderilir (REGRESYON)", channel.SendCount == 1, $"send={channel.SendCount}");

        // Soğuma süresi içinde ikinci çekim atlanmalı.
        await handler.HandleAsync(settings, new LoginFailureContext { AttemptCount = 3 }, CancellationToken.None);
        Check("Soğuma süresi çekimi engeller", camera.CaptureCount == 1 && channel.SendCount == 1);

        // Kanallar kapalıyken fotoğraf çekilir ama gönderim yapılmaz.
        var quietChannel = new FakeChannel();
        var quietDispatcher = new NotificationDispatcher(new[] { quietChannel }, logger);
        var quietCamera = new FakeCamera(Path.Combine(dir, "foto2.jpg"));
        var quietSettings = SettingsManager.CreateDefaults();
        quietSettings.CaptureDirectory = dir;
        quietSettings.Trigger.CooldownSeconds = 0;
        var quietHandler = new IntrusionCaptureHandler(quietCamera, quietDispatcher, logger);
        await quietHandler.HandleAsync(quietSettings, new LoginFailureContext { AttemptCount = 2 }, CancellationToken.None);
        Check("Kanallar pasifken gönderim yok", quietChannel.SendCount == 0 && quietCamera.CaptureCount == 1);

        // Seri çekim: BurstCount kadar kare çekilir, bildirim tek kez gider.
        var burstChannel = new FakeChannel();
        var burstDispatcher = new NotificationDispatcher(new[] { burstChannel }, logger);
        var burstCamera = new FakeCamera(Path.Combine(dir, "burst.jpg"));
        var burstSettings = SettingsManager.CreateDefaults();
        burstSettings.CaptureDirectory = dir;
        burstSettings.Trigger.CooldownSeconds = 0;
        burstSettings.Camera.BurstCount = 3;
        burstSettings.Camera.BurstIntervalMs = 0;
        burstSettings.Notifications.Telegram.Enabled = true;
        var burstHandler = new IntrusionCaptureHandler(burstCamera, burstDispatcher, logger);
        await burstHandler.HandleAsync(burstSettings, new LoginFailureContext { AttemptCount = 2 }, CancellationToken.None);
        Check("Seri çekim ayarlanan kare sayısını çeker", burstCamera.CaptureCount == 3, burstCamera.CaptureCount.ToString());
        Check("Seri çekimde tek bildirim gider", burstChannel.SendCount == 1, burstChannel.SendCount.ToString());

        // Saklama süresi: eski fotoğraf temizlenir.
        var oldPath = Path.Combine(dir, "eski.jpg");
        File.WriteAllBytes(oldPath, new byte[] { 0x01 });
        File.SetCreationTimeUtc(oldPath, DateTime.UtcNow.AddDays(-10));
        var retentionCamera = new FakeCamera(Path.Combine(dir, "yeni.jpg"));
        var retentionDispatcher = new NotificationDispatcher(new[] { new FakeChannel() }, logger);
        var retentionSettings = SettingsManager.CreateDefaults();
        retentionSettings.CaptureDirectory = dir;
        retentionSettings.Trigger.CooldownSeconds = 0;
        retentionSettings.MaxStoredPhotos = 0;
        retentionSettings.RetentionDays = 2;
        var retentionHandler = new IntrusionCaptureHandler(retentionCamera, retentionDispatcher, logger);
        await retentionHandler.HandleAsync(retentionSettings, new LoginFailureContext { AttemptCount = 2 }, CancellationToken.None);
        Check("Saklama süresini aşan fotoğraf silinir", !File.Exists(oldPath));

        try { Directory.Delete(dir, recursive: true); } catch { /* yoksay */ }
    }

    private static void TestCameraEnumerator()
    {
        Section("CameraEnumerator");
        var cameras = CameraEnumerator.GetCameras();
        Check("Kamera listesi boş değil", cameras.Count > 0);
        Check("Kamera indeksleri sıralı", cameras.Select(c => c.Index).SequenceEqual(Enumerable.Range(0, cameras.Count)));

        var canOpen = CameraEnumerator.CanOpen(999, out var error);
        Check("Geçersiz indeks açılamaz ve hata verir", !canOpen && !string.IsNullOrWhiteSpace(error));
    }

    private static void TestWindowsIdentity()
    {
        Section("WindowsIdentityHelper");
        Check("IsElevated istisna fırlatmaz", WindowsIdentityHelper.IsElevated() || !WindowsIdentityHelper.IsElevated());
        Check("CurrentUserName boş değil", !string.IsNullOrWhiteSpace(WindowsIdentityHelper.CurrentUserName()));
        Check("CurrentSessionId okunur", WindowsIdentityHelper.CurrentSessionId() >= 0, WindowsIdentityHelper.CurrentSessionId().ToString());
        Check("IsSessionZero tutarlı", WindowsIdentityHelper.IsSessionZero == (WindowsIdentityHelper.CurrentSessionId() == 0));
        Check("IsSameAccount kendini tanır", WindowsIdentityHelper.IsSameAccount(WindowsIdentityHelper.CurrentUserName()));
        Check("IsSameAccount boş adı reddeder", !WindowsIdentityHelper.IsSameAccount(""));
        Check("IsUserDesktopAvailable istisna fırlatmaz", WindowsIdentityHelper.IsUserDesktopAvailable() || true);
    }

    private static void TestServiceControl()
    {
        Section("ServiceControlHelper");
        var state = ServiceControlHelper.GetState();
        Check("GetState tanımlı bir değer döndürür", Enum.IsDefined(state), state.ToString());
        Check("IsInstalled istisna fırlatmaz", ServiceControlHelper.IsInstalled() || !ServiceControlHelper.IsInstalled());
        var (exitCode, output) = ServiceControlHelper.RunProcess("cmd.exe", "/c echo ok");
        Check("RunProcess çıktı toplar", exitCode == 0 && output.Contains("ok", StringComparison.OrdinalIgnoreCase), $"{exitCode}:{output}");
        var timeout = ServiceControlHelper.RunProcess("cmd.exe", "/c ping -n 5 127.0.0.1 > nul", timeoutMs: 200);
        Check("RunProcess zaman aşımını yönetir", timeout.ExitCode == -1, timeout.ExitCode.ToString());
    }

    private static void TestSecurityLogMonitor()
    {
        Section("SecurityLogMonitor");
        var logger = new FileLogger(Path.Combine(TempDir(), "sec.log"));
        using var monitor = new SecurityLogMonitor(logger);
        var failed = 0;
        monitor.FailedLoginDetected += (_, _) => Interlocked.Increment(ref failed);

        // Yetki yoksa Start false döner ama istisna fırlatmamalı.
        var started = monitor.Start();
        Check("Start istisna fırlatmaz", started || !started);
        Check("IsWatching Start sonucuyla tutarlı", monitor.IsWatching == started);
        monitor.Stop();
        Check("Stop sonrası izleme durur", !monitor.IsWatching);
    }

    private static void TestFileLogger()
    {
        Section("FileLogger");
        var dir = TempDir();
        var path = Path.Combine(dir, "log", "test.log");
        using var logger = new FileLogger(path);
        logger.Info("birinci satır");
        logger.Error("ikinci satır", new InvalidOperationException("boom"));

        Check("Günlük dosyası oluşturulur", File.Exists(path));
        var text = File.ReadAllText(path);
        Check("Info satırı yazılır", text.Contains("birinci satır", StringComparison.Ordinal));
        Check("Hata satırı istisna türünü içerir", text.Contains("InvalidOperationException", StringComparison.Ordinal));
        try { Directory.Delete(dir, recursive: true); } catch { /* yoksay */ }
    }

    private static void TestServiceHost()
    {
        Section("Servis DI kapsayıcısı");
        try
        {
            var builder = OturumKalkani.Service.Program.CreateHostBuilder(Array.Empty<string>(), isConsole: true);
            using var host = builder.Build();

            var services = host.Services;
            Check("NotificationDispatcher çözülebilir", services.GetService<NotificationDispatcher>() is not null);
            Check("ICameraCaptureService çözülebilir", services.GetService<ICameraCaptureService>() is not null);
            Check("IntrusionCaptureHandler çözülebilir", services.GetService<IntrusionCaptureHandler>() is not null);
            Check("SecurityLogMonitor çözülebilir", services.GetService<SecurityLogMonitor>() is not null);

            var options = services.GetService<IOptionsMonitor<AppSettings>>();
            Check("IOptionsMonitor<AppSettings> çözülebilir ve eşik okunur", options is not null && options.CurrentValue.FailedLoginThreshold >= 1);

            var hosted = services.GetServices<IHostedService>().ToList();
            Check("Arka plan servisi kayıtlı", hosted.Any(h => h is OturumKalkani.Service.Hosting.OturumKalkaniService));
        }
        catch (Exception ex)
        {
            Check("Servis ana bilgisayarı kurulabilir", false, ex.GetType().Name + ": " + ex.Message);
        }
    }

    // ------------------------------------------------------------------ sahte uygulamalar

    private sealed class FakeChannel : INotificationChannel
    {
        private AppSettings _settings = new();
        public int SendCount;

        public bool IsEnabled => _settings.Notifications.Telegram.Enabled;
        public string DisplayName => "Sahte";
        public void Configure(AppSettings settings) => _settings = settings;

        public Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default)
        {
            SendCount++;
            return Task.FromResult(new NotificationResult { Channel = DisplayName, Success = true, Message = "ok", Elapsed = TimeSpan.Zero });
        }
    }

    private sealed class ThrowingChannel : INotificationChannel
    {
        public bool IsEnabled => true;
        public string DisplayName => "Hatalı";
        public void Configure(AppSettings settings) { }

        public Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default)
            => throw new InvalidOperationException("kanal patladı");
    }

    private sealed class FakeCamera : ICameraCaptureService
    {
        private readonly string _path;
        public FakeCamera(string path) => _path = path;
        public int CaptureCount;

        public Task<CaptureResult> CaptureAsync(CameraSettings camera, string outputDirectory, CancellationToken cancellationToken = default)
        {
            CaptureCount++;
            return Task.FromResult(CaptureResult.Ok(_path, TimeSpan.FromMilliseconds(1)));
        }

        public Task PreviewAsync(CameraSettings camera, Action<byte[]> onFrame, CancellationToken cancellationToken)
            => Task.CompletedTask;
    }

    private sealed class StubHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;
        private readonly string _body;

        public StubHandler(HttpStatusCode status, string body)
        {
            _status = status;
            _body = body;
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
            => Task.FromResult(new HttpResponseMessage(_status)
            {
                Content = new StringContent(_body, Encoding.UTF8, "application/json")
            });
    }
}
