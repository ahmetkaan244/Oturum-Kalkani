using System.Collections.ObjectModel;
using System.ServiceProcess;
using System.Windows;
using System.Windows.Threading;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Monitoring;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.Security;
using OturumKalkani.Core.ServiceControl;
using OturumKalkani.UI.Services;

namespace OturumKalkani.UI.ViewModels;

/// <summary>Kontrol Paneli sekmesi: servis durumu ve tek tıkla kurulum/başlatma/durdurma/kaldırma.</summary>
public sealed class DashboardViewModel : ObservableObject
{
    private readonly FileLogger _logger;
    private readonly DispatcherTimer _timer;

    /// <summary>Yükseltilmiş kopya kapandıysa artık yenileme/yayın yapılmaz.</summary>
    private bool _elevatedCopyClosed;
    private OturumKalkaniServiceState _state = OturumKalkaniServiceState.NotInstalled;
    private string _statusDetail = "Durum okunuyor...";
    private bool _isBusy;
    private bool _isElevated;
    private string _auditingStatus = "Denetim ilkesi okunuyor...";
    private string _settingsPath = AppConstants.SettingsFilePath;
    private string _capturePath = AppConstants.DefaultCaptureDirectory;
    private string _lastLogLine = "Henüz günlük kaydı yok.";
    private string _monitorHealthText = "Servis sağlık bilgisi henüz yok.";
    private bool _monitorHealthy;

    public DashboardViewModel(FileLogger logger)
    {
        _logger = logger;

        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        InstallCommand = new AsyncRelayCommand(InstallAsync, () => !IsBusy);
        StopCommand = new AsyncRelayCommand(StopAsync, () => !IsBusy && State == OturumKalkaniServiceState.Running);
        RemoveCommand = new AsyncRelayCommand(RemoveAsync, () => !IsBusy && State != OturumKalkaniServiceState.NotInstalled);
        OpenSettingsFolderCommand = new RelayCommand(() => OpenFolder(AppConstants.ProgramDataDirectory));
        OpenCaptureFolderCommand = new RelayCommand(() => OpenFolder(CapturePath));
        OpenLogCommand = new RelayCommand(OpenLog);
        ElevateCommand = new RelayCommand(Elevate);
        CheckAuditingCommand = new AsyncRelayCommand(CheckAuditingAsync);

        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(4) };
        _timer.Tick += async (_, _) => await RefreshAsync();
    }

    public AsyncRelayCommand RefreshCommand { get; }
    public AsyncRelayCommand InstallCommand { get; }
    public AsyncRelayCommand StopCommand { get; }
    public AsyncRelayCommand RemoveCommand { get; }
    public RelayCommand OpenSettingsFolderCommand { get; }
    public RelayCommand OpenCaptureFolderCommand { get; }
    public RelayCommand OpenLogCommand { get; }
    public RelayCommand ElevateCommand { get; }
    public AsyncRelayCommand CheckAuditingCommand { get; }

    /// <summary>Servis durumunu her yenilediğinde tetiklenir (tepsi simgesi için).</summary>
    public event EventHandler<OturumKalkaniServiceState>? StateChanged;

    /// <summary>Kurulum/kaldırma bittiğinde tetiklenir (Galeri yenilemesi için).</summary>
    public event EventHandler? SettingsChanged;

    public OturumKalkaniServiceState State
    {
        get => _state;
        private set
        {
            if (!SetProperty(ref _state, value))
            {
                return;
            }

            OnPropertyChanged(nameof(StateText));
            OnPropertyChanged(nameof(StateBrushKey));
            OnPropertyChanged(nameof(IsRunning));
            RaiseCommandStates();
            StateChanged?.Invoke(this, value);
        }
    }

    public string StateText => State switch
    {
        OturumKalkaniServiceState.Running => "Çalışıyor",
        OturumKalkaniServiceState.Stopped => "Durduruldu",
        OturumKalkaniServiceState.NotInstalled => "Kurulu Değil",
        OturumKalkaniServiceState.Transitioning => "İşleniyor…",
        _ => "Bilinmiyor"
    };

    public string StateBrushKey => State switch
    {
        OturumKalkaniServiceState.Running => "AccentGreenBrush",
        OturumKalkaniServiceState.Stopped => "AccentAmberBrush",
        OturumKalkaniServiceState.NotInstalled => "TextMutedBrush",
        _ => "AccentBlueBrush"
    };

    public bool IsRunning => State == OturumKalkaniServiceState.Running;

    public string StatusDetail
    {
        get => _statusDetail;
        private set => SetProperty(ref _statusDetail, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set
        {
            if (SetProperty(ref _isBusy, value))
            {
                RaiseCommandStates();
            }
        }
    }

    public bool IsElevated
    {
        get => _isElevated;
        private set => SetProperty(ref _isElevated, value);
    }

    public string AuditingStatus
    {
        get => _auditingStatus;
        private set => SetProperty(ref _auditingStatus, value);
    }

    public string SettingsPath
    {
        get => _settingsPath;
        private set => SetProperty(ref _settingsPath, value);
    }

    public string CapturePath
    {
        get => _capturePath;
        private set => SetProperty(ref _capturePath, value);
    }

    public string LastLogLine
    {
        get => _lastLogLine;
        private set => SetProperty(ref _lastLogLine, value);
    }

    /// <summary>Servisin son sağlık raporu (izleme gerçekten çalışıyor mu?).</summary>
    public string MonitorHealthText
    {
        get => _monitorHealthText;
        private set => SetProperty(ref _monitorHealthText, value);
    }

    /// <summary>Sağlık durumu iyi mi (renk seçimi için).</summary>
    public bool MonitorHealthy
    {
        get => _monitorHealthy;
        private set
        {
            if (SetProperty(ref _monitorHealthy, value))
            {
                OnPropertyChanged(nameof(MonitorHealthBrushKey));
            }
        }
    }

    public string MonitorHealthBrushKey => MonitorHealthy ? "AccentGreenBrush" : "AccentAmberBrush";

    public string ServiceName => AppConstants.ServiceName;
    public string ServiceDisplayName => AppConstants.ServiceDisplayName;

    public void StartMonitoring()
    {
        _timer.Start();
        _ = RefreshAsync();
    }

    public void StopMonitoring() => _timer.Stop();

    /// <summary>Durumu ve bilgi kartlarını yeniler.</summary>
    public async Task RefreshAsync()
    {
        try
        {
            IsElevated = WindowsIdentityHelper.IsElevated();

            var state = await Task.Run(() => ServiceControlHelper.GetState());
            State = state;

            StatusDetail = state switch
            {
                OturumKalkaniServiceState.Running => "Servis Windows Güvenlik Günlüğü'nü dinliyor ve kilit ekranında da etkin.",
                OturumKalkaniServiceState.Stopped => "Servis kurulu ancak durdurulmuş. Başlatmak için \"Servisi Kur ve Başlat\" düğmesini kullanın.",
                OturumKalkaniServiceState.NotInstalled => "Servis henüz kurulmadı. Kurulum için yönetici izni istenecek.",
                OturumKalkaniServiceState.Transitioning => "Windows servis denetleyicisi işlemi sürdürüyor…",
                _ => "Servis durumu okunamadı. Yönetici izinleriyle tekrar deneyin."
            };

            var settings = await Task.Run(() => SettingsManager.LoadOrCreate());
            SettingsPath = AppConstants.SettingsFilePath;
            CapturePath = settings.CaptureDirectory;

            var health = await Task.Run(() => HealthStatusStore.Read(AppConstants.HealthFilePath));
            if (health is null)
            {
                MonitorHealthy = false;
                MonitorHealthText = state == OturumKalkaniServiceState.Running
                    ? "Servis sağlık raporu henüz yazılmadı (birkaç saniye bekleyin)."
                    : "Servis çalışmadığı için sağlık raporu yok.";
            }
            else
            {
                var age = DateTimeOffset.UtcNow - health.UpdatedUtc;
                var stale = age > TimeSpan.FromMinutes(5);
                MonitorHealthy = health.IsWatching && !stale;
                MonitorHealthText = stale
                    ? $"Sağlık raporu eski ({age.TotalMinutes:0} dk önce). Servis yanıt vermiyor olabilir."
                    : health.Summary;
            }

            LastLogLine = await Task.Run(ReadLastLogLineAsync);
        }
        catch (Exception ex)
        {
            StatusDetail = $"Durum okunamadı: {ex.Message}";
        }
    }

    private async Task CheckAuditingAsync()
    {
        var result = await Task.Run(ServiceControlHelper.QueryLogonAuditing);
        if (!result.Success)
        {
            AuditingStatus = "Denetim ilkesi okunamadı (yönetici izni gerekir).";
            return;
        }

        AuditingStatus = result.Output.Contains("Failure", StringComparison.OrdinalIgnoreCase)
                         || result.Output.Contains("Başarısız", StringComparison.OrdinalIgnoreCase)
                         || result.Output.Contains("Hata", StringComparison.OrdinalIgnoreCase)
            ? "Başarısız oturum açma denetimi: etkin."
            : "Başarısız oturum açma denetimi: kapalı olabilir. Kurulum sırasında otomatik etkinleştirilir.";
    }

    private async Task InstallAsync()
    {
        _logger.Info($"Kurulum istendi. Yönetici: {WindowsIdentityHelper.IsElevated()}.");
        if (!WindowsIdentityHelper.IsElevated())
        {
            _logger.Info("Yönetici değil; yükseltme onayı isteniyor.");
            var answer = MessageBox.Show(
                "Servis kurulumu ve auditpol ayarları yönetici izni gerektirir.\n\nOturumKalkani yönetici olarak yeniden başlatılsın mı?",
                "Yönetici izni gerekli", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                Elevate();
            }

            return;
        }

        // Yükseltilmiş kopyada (--elevated) kullanıcı onayı zaten verildi; doğrudan kur.
        var isElevatedRestart = Environment.GetCommandLineArgs()
            .Any(a => string.Equals(a, "--elevated", StringComparison.OrdinalIgnoreCase));

        // Tepsi simgesi / tüm pencere kalıcı olarak gizli olsa bile görünür bir pencere gerekir.
        if (Application.Current.MainWindow is { IsVisible: false } mainWindow)
        {
            mainWindow.Show();
            mainWindow.WindowState = WindowState.Normal;
            mainWindow.Activate();
        }

        IsBusy = true;
        try
        {
            var executable = ServiceInstaller.FindServiceExecutable();
            if (executable is null)
            {
                MessageBox.Show(
                    "Servis çalıştırılabilir dosyası bulunamadı.\n\n" +
                    "Çözümü \"Release\" olarak yayımlayın:\n" +
                    "dotnet publish src/OturumKalkani.Service -c Release -r win-x64 --self-contained false -o publish/service",
                    "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var progress = new Progress<string>(message => StatusDetail = message);
            var result = await ServiceInstaller.InstallAndStartAsync(executable, progress);
            _logger.Info($"Servis kurulumu: {result.Message}");

            // Yönetici kopyasında uzun bilgi penceresi açmak yerine sonucu tek satırda özetleyip
            // kopyayı kapatıyoruz; böylece arkada ikinci bir pencere kalmıyor.
            if (isElevatedRestart)
            {
                CloseElevatedCopy(result.Success, result.Message);
                return;
            }

            MessageBox.Show(result.Message, "Oturum Kalkanı",
                MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            if (!_elevatedCopyClosed)
            {
                await RefreshAsync();
                SettingsChanged?.Invoke(this, EventArgs.Empty);
            }
        }
    }

    private async Task StopAsync()
    {
        IsBusy = true;
        try
        {
            var result = await Task.Run(() => ServiceControlHelper.StopService());
            _logger.Info($"Servis durdurma: {result.Message}");
            MessageBox.Show(result.Message, "Oturum Kalkanı", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    private async Task RemoveAsync()
    {
        _logger.Info($"Kurulum istendi. Yönetici: {WindowsIdentityHelper.IsElevated()}.");
        if (!WindowsIdentityHelper.IsElevated())
        {
            _logger.Info("Yönetici değil; yükseltme onayı isteniyor.");
            var answer = MessageBox.Show(
                "Servisi kaldırmak için yönetici izni gerekir.\n\nOturumKalkani yönetici olarak yeniden başlatılsın mı?",
                "Yönetici izni gerekli", MessageBoxButton.YesNo, MessageBoxImage.Question);

            if (answer == MessageBoxResult.Yes)
            {
                Elevate();
            }

            return;
        }

        var confirm = MessageBox.Show(
            "Oturum Kalkanı servisi kaldırılacak. Yakalanan fotoğraflar ve ayarlar silinmez.\n\nDevam edilsin mi?",
            "Servisi kaldır", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        IsBusy = true;
        try
        {
            var result = await ServiceInstaller.UninstallAsync();
            _logger.Info($"Servis kaldırma: {result.Message}");
            MessageBox.Show(result.Message, "Oturum Kalkanı", MessageBoxButton.OK,
                result.Success ? MessageBoxImage.Information : MessageBoxImage.Warning);
        }
        finally
        {
            IsBusy = false;
            await RefreshAsync();
        }
    }

    private void Elevate()
    {
        _logger.Info("Yükseltilmiş kopya başlatılıyor (--elevated).");
        if (ServiceInstaller.RestartElevated())
        {
            _elevatedCopyClosed = true;
            Application.Current.Shutdown();
        }
    }

    /// <summary>
    /// Yükseltilmiş kopyanın işi bittiğinde: yalnızca başarılı kurulumda kısa bir bilgi gösterir,
    /// ardından kopyayı kapatır. Kapanma her durumda yapılır; hata olursa kullanıcı günlükten
    /// ayrıntıyı görebilsin diye ileti kutusu açık kalır.
    /// </summary>
    private void CloseElevatedCopy(bool success, string message)
    {
        _elevatedCopyClosed = true;
        _logger.Info(success
            ? "Kurulum tamamlandı; yönetici kopyası kapanıyor."
            : "Kurulum başarısız; yönetici kopyası kapanıyor.");

        if (!success)
        {
            MessageBox.Show(message, "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }

        // Kapanma her yolda çalışsın: ileti kutusu bir hata fırlatsa bile.
        var dispatcher = Application.Current.Dispatcher;
        dispatcher.BeginInvoke(new Action(() => Application.Current.Shutdown()));
    }

    private static void OpenFolder(string path)
    {
        try
        {
            Directory.CreateDirectory(path);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = path,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Klasör açılamadı: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void OpenLog()
    {
        try
        {
            if (!File.Exists(AppConstants.LogFilePath))
            {
                MessageBox.Show("Henüz günlük dosyası oluşmadı.", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = AppConstants.LogFilePath,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Günlük açılamadı: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private static string ReadLastLogLineAsync()
    {
        try
        {
            if (!File.Exists(AppConstants.LogFilePath))
            {
                return "Henüz günlük kaydı yok.";
            }

            using var stream = new FileStream(AppConstants.LogFilePath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using var reader = new StreamReader(stream);
            var lastLine = "Henüz günlük kaydı yok.";
            while (reader.ReadLine() is { } line)
            {
                if (!string.IsNullOrWhiteSpace(line))
                {
                    lastLine = line;
                }
            }

            return lastLine;
        }
        catch
        {
            return "Günlük okunamadı.";
        }
    }

    private void RaiseCommandStates()
    {
        InstallCommand.RaiseCanExecuteChanged();
        StopCommand.RaiseCanExecuteChanged();
        RemoveCommand.RaiseCanExecuteChanged();
    }
}
