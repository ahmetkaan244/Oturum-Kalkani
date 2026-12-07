using System.ServiceProcess;
using System.Text;

namespace OturumKalkani.Core.ServiceControl;

/// <summary>Servisin Windows'taki durumu (arayüzde gösterilen sadeleştirilmiş hâli).</summary>
public enum OturumKalkaniServiceState
{
    /// <summary>Servis kurulu değil.</summary>
    NotInstalled,

    /// <summary>Kurulu ve çalışıyor.</summary>
    Running,

    /// <summary>Kurulu ama durdurulmuş.</summary>
    Stopped,

    /// <summary>Başlatılıyor / durduruluyor gibi geçici bir durumda.</summary>
    Transitioning,

    /// <summary>Durum okunamadı (yetki yok vb.).</summary>
    Unknown
}

/// <summary>
/// Windows Servis Denetim Yöneticisi (SCM) işlemleri. Hem arayüz hem servis bu sınıfı kullanır;
/// böylece <c>sc.exe</c> / <see cref="ServiceController"/> mantığı tek yerde durur.
/// </summary>
public static class ServiceControlHelper
{
    /// <summary>Servis yüklü mü?</summary>
    public static bool IsInstalled(string serviceName = Configuration.AppConstants.ServiceName)
    {
        try
        {
            using var controller = new ServiceController(serviceName);
            _ = controller.Status;
            return true;
        }
        catch (InvalidOperationException)
        {
            // Servis yüklü değil.
            return false;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>Servisin ham SCM durumu; yüklü değilse <c>null</c>.</summary>
    public static ServiceControllerStatus? GetStatus(string serviceName = Configuration.AppConstants.ServiceName)
    {
        try
        {
            using var controller = new ServiceController(serviceName);
            return controller.Status;
        }
        catch
        {
            return null;
        }
    }

    /// <summary>Servisin sadeleştirilmiş durumu.</summary>
    public static OturumKalkaniServiceState GetState(string serviceName = Configuration.AppConstants.ServiceName)
    {
        var status = GetStatus(serviceName);
        return status switch
        {
            null => IsInstalled(serviceName) ? OturumKalkaniServiceState.Unknown : OturumKalkaniServiceState.NotInstalled,
            ServiceControllerStatus.Running => OturumKalkaniServiceState.Running,
            ServiceControllerStatus.Stopped => OturumKalkaniServiceState.Stopped,
            ServiceControllerStatus.StartPending => OturumKalkaniServiceState.Transitioning,
            ServiceControllerStatus.StopPending => OturumKalkaniServiceState.Transitioning,
            ServiceControllerStatus.ContinuePending => OturumKalkaniServiceState.Transitioning,
            ServiceControllerStatus.PausePending => OturumKalkaniServiceState.Transitioning,
            ServiceControllerStatus.Paused => OturumKalkaniServiceState.Stopped,
            _ => OturumKalkaniServiceState.Unknown
        };
    }

    /// <summary>Servisin beklenen duruma gelmesini bekler.</summary>
    public static bool WaitForStatus(ServiceControllerStatus desired, TimeSpan timeout, string serviceName = Configuration.AppConstants.ServiceName)
    {
        var deadline = DateTime.UtcNow + timeout;

        while (DateTime.UtcNow < deadline)
        {
            var status = GetStatus(serviceName);
            if (status == desired)
            {
                return true;
            }

            if (status is null)
            {
                return false;
            }

            Thread.Sleep(400);
        }

        return false;
    }

    /// <summary>Servisi başlatır ve "Çalışıyor" durumuna gelmesini bekler.</summary>
    public static (bool Success, string Message) StartService(string serviceName = Configuration.AppConstants.ServiceName)
    {
        try
        {
            using var controller = new ServiceController(serviceName);
            controller.Refresh();

            if (controller.Status == ServiceControllerStatus.Running)
            {
                return (true, "Servis zaten çalışıyor.");
            }

            controller.Start();
            controller.WaitForStatus(ServiceControllerStatus.Running, TimeSpan.FromSeconds(45));
            return (true, "Servis başlatıldı.");
        }
        catch (InvalidOperationException ex)
        {
            return (false, $"Servis başlatılamadı: {ex.Message}");
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            return (false, "Servis 45 saniye içinde başlamadı. Olay Görüntüleyicisi > Windows Günlükleri > Uygulama günlüğüne bakın.");
        }
        catch (Exception ex)
        {
            return (false, $"Servis başlatılamadı: {ex.Message}");
        }
    }

    /// <summary>Servisi durdurur ve "Durduruldu" durumuna gelmesini bekler.</summary>
    public static (bool Success, string Message) StopService(string serviceName = Configuration.AppConstants.ServiceName)
    {
        try
        {
            using var controller = new ServiceController(serviceName);
            controller.Refresh();

            if (controller.Status == ServiceControllerStatus.Stopped)
            {
                return (true, "Servis zaten durmuş.");
            }

            controller.Stop();
            controller.WaitForStatus(ServiceControllerStatus.Stopped, TimeSpan.FromSeconds(45));
            return (true, "Servis durduruldu.");
        }
        catch (System.ServiceProcess.TimeoutException)
        {
            return (false, "Servis 45 saniye içinde durmadı.");
        }
        catch (Exception ex)
        {
            return (false, $"Servis durdurulamadı: {ex.Message}");
        }
    }

    /// <summary>Servisin görünen adı ve açıklamasını ayarlar (sc.exe config / description).</summary>
    public static (bool Success, string Output) ConfigureMetadata(string serviceName, string displayName, string description)
    {
        var config = RunSc($"config \"{serviceName}\" DisplayName= \"{displayName}\" start= auto");
        if (config.ExitCode != 0)
        {
            return (false, config.Output);
        }

        var desc = RunSc($"description \"{serviceName}\" \"{description}\"");
        return (desc.ExitCode == 0, desc.Output);
    }

    /// <summary>
    /// <c>auditpol</c> ile "Oturum Açma" kategorisinde başarısız denetimi etkinleştirir.
    /// 4625 olaylarının güvenlik günlüğüne düşmesi için zorunludur.
    /// </summary>
    public static (bool Success, string Output) EnableFailedLogonAuditing()
    {
        foreach (var name in LogonSubcategoryNames)
        {
            var result = RunProcess("auditpol.exe", $"/set /subcategory:{name} /failure:enable");
            if (result.ExitCode == 0)
            {
                return (true, result.Output);
            }
        }

        return (false, "Başarısız oturum açma denetimi etkinleştirilemedi (yönetici yetkisi gerekebilir).");
    }

    /// <summary>Geçerli başarısız oturum açma denetim ilkesini okur.</summary>
    /// <remarks>
    /// Alt kategori adları Windows diline göre yerelleştirilir; bu yüzden önce dil bağımsız GUID,
    /// sonra İngilizce ve Türkçe adlar denenir.
    /// </remarks>
    public static (bool Success, string Output) QueryLogonAuditing()
    {
        foreach (var name in LogonSubcategoryNames)
        {
            var result = RunProcess("auditpol.exe", $"/get /subcategory:{name}");
            if (result.ExitCode == 0)
            {
                return (true, result.Output);
            }
        }

        return (false, "Denetim ilkesi okunamadı (yönetici yetkisi gerekebilir).");
    }

    /// <summary>
    /// "Oturum Açma" alt kategorisinin denendiği adlar: dil bağımsız GUID, İngilizce ve Türkçe adlar.
    /// </summary>
    private static readonly string[] LogonSubcategoryNames =
    {
        "{0CCE9210-69AE-11D9-BED3-505054503030}",
        "\"Logon\"",
        "\"Oturum Açma\""
    };

    /// <summary>sc.exe komutunu çalıştırır.</summary>
    public static (int ExitCode, string Output) RunSc(string arguments, int timeoutMs = 60_000)
        => RunProcess("sc.exe", arguments, timeoutMs);

    /// <summary>Bir konsol komutunu çalıştırır, çıktısını toplar. İstisna fırlatmaz.</summary>
    public static (int ExitCode, string Output) RunProcess(string fileName, string arguments, int timeoutMs = 60_000)
    {
        try
        {
            var startInfo = new System.Diagnostics.ProcessStartInfo
            {
                FileName = fileName,
                Arguments = arguments,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false,
                CreateNoWindow = true,
                StandardOutputEncoding = Encoding.UTF8
            };

            using var process = System.Diagnostics.Process.Start(startInfo);
            if (process is null)
            {
                return (-1, $"{fileName} başlatılamadı.");
            }

            // stdout ve stderr aynı anda okunmalı: biri dolu tamponda beklerken diğerini
            // sırayla okumak (özellikle uzun çıktıda) kilitlenmeye yol açabilir.
            var stdoutTask = process.StandardOutput.ReadToEndAsync();
            var stderrTask = process.StandardError.ReadToEndAsync();

            if (!process.WaitForExit(timeoutMs))
            {
                try
                {
                    process.Kill(entireProcessTree: true);
                }
                catch
                {
                    // Yoksay.
                }

                return (-1, $"{fileName} zaman aşımına uğradı.");
            }

            process.WaitForExit();
            var output = new StringBuilder();
            output.Append(stdoutTask.GetAwaiter().GetResult());
            output.Append(stderrTask.GetAwaiter().GetResult());
            return (process.ExitCode, output.ToString().Trim());
        }
        catch (Exception ex)
        {
            return (-1, $"{fileName} çalıştırılamadı: {ex.Message}");
        }
    }
}
