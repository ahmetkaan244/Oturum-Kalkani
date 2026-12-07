using System.Collections.ObjectModel;
using System.Windows;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Security;

namespace OturumKalkani.UI.ViewModels;

/// <summary>Genel Ayarlar sekmesi: eşik, kamera, ısınma süresi ve kayıt klasörü.</summary>
public sealed class GeneralSettingsViewModel : ObservableObject
{
    private readonly FileLogger _logger;
    private int _failedLoginThreshold = 2;
    private CameraInfo? _selectedCamera;
    private int _cameraWarmupMs = 1500;
    private string _captureDirectory = AppConstants.DefaultCaptureDirectory;
    private int _maxStoredPhotos = 500;
    private int _retentionDays;
    private int _burstCount = 1;
    private int _burstIntervalMs = 300;
    private int _healthReportIntervalSeconds = 30;
    private string _ignoredUsersText = string.Empty;
    private string _ignoredSourceAddressesText = string.Empty;
    private bool _restrictSettingsFileAcl;
    private bool _includeKerberosFailures = true;
    private bool _includeAccountLockouts = true;
    private bool _includeExplicitCredentialLogons;
    private bool _isDirty;
    private string _statusMessage = "Ayarlar diskten yüklendi.";
    private bool _isBusy;

    public GeneralSettingsViewModel(FileLogger logger)
    {
        _logger = logger;

        Cameras = new ObservableCollection<CameraInfo>();
        RefreshCamerasCommand = new AsyncRelayCommand(RefreshCamerasAsync);
        BrowseFolderCommand = new RelayCommand(BrowseFolder);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        TestCameraCommand = new RelayCommand(TestCamera);
        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ResetCommand = new RelayCommand(ResetToDefaults);
    }

    public ObservableCollection<CameraInfo> Cameras { get; }

    public AsyncRelayCommand RefreshCamerasCommand { get; }
    public RelayCommand BrowseFolderCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public RelayCommand TestCameraCommand { get; }
    public AsyncRelayCommand SaveCommand { get; }
    public RelayCommand ResetCommand { get; }

    /// <summary>Canlı önizleme penceresi açılması istendiğinde tetiklenir.</summary>
    public event EventHandler<CameraSettings>? PreviewRequested;

    public int FailedLoginThreshold
    {
        get => _failedLoginThreshold;
        set
        {
            if (SetProperty(ref _failedLoginThreshold, Math.Clamp(value, 1, 100)))
            {
                MarkDirty();
            }
        }
    }

    public CameraInfo? SelectedCamera
    {
        get => _selectedCamera;
        set
        {
            if (SetProperty(ref _selectedCamera, value))
            {
                MarkDirty();
            }
        }
    }

    public int CameraWarmupMs
    {
        get => _cameraWarmupMs;
        set
        {
            if (SetProperty(ref _cameraWarmupMs, Math.Clamp(value, 0, 30_000)))
            {
                MarkDirty();
            }
        }
    }

    public string CaptureDirectory
    {
        get => _captureDirectory;
        set
        {
            if (SetProperty(ref _captureDirectory, value))
            {
                MarkDirty();
            }
        }
    }

    public int MaxStoredPhotos
    {
        get => _maxStoredPhotos;
        set
        {
            if (SetProperty(ref _maxStoredPhotos, Math.Clamp(value, 0, 100_000)))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Fotoğrafların saklanacağı gün sayısı (0 = süre sınırı yok).</summary>
    public int RetentionDays
    {
        get => _retentionDays;
        set
        {
            if (SetProperty(ref _retentionDays, Math.Clamp(value, 0, 3650)))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Eşik aşıldığında çekilecek kare sayısı (1-10).</summary>
    public int BurstCount
    {
        get => _burstCount;
        set
        {
            if (SetProperty(ref _burstCount, Math.Clamp(value, 1, 10)))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Seri çekimler arası bekleme (ms).</summary>
    public int BurstIntervalMs
    {
        get => _burstIntervalMs;
        set
        {
            if (SetProperty(ref _burstIntervalMs, Math.Clamp(value, 0, 5000)))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Servis sağlık raporu aralığı (saniye).</summary>
    public int HealthReportIntervalSeconds
    {
        get => _healthReportIntervalSeconds;
        set
        {
            if (SetProperty(ref _healthReportIntervalSeconds, Math.Clamp(value, 5, 3600)))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Yok sayılacak kullanıcılar (her satır bir ad, "*" joker desteklenir).</summary>
    public string IgnoredUsersText
    {
        get => _ignoredUsersText;
        set
        {
            if (SetProperty(ref _ignoredUsersText, value))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Yok sayılacak kaynak IP/adresleri (her satır bir değer, "*" joker desteklenir).</summary>
    public string IgnoredSourceAddressesText
    {
        get => _ignoredSourceAddressesText;
        set
        {
            if (SetProperty(ref _ignoredSourceAddressesText, value))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>Ayar dosyası ACL'i yalnızca SYSTEM/Administrators ile sınırlansın mı.</summary>
    public bool RestrictSettingsFileAcl
    {
        get => _restrictSettingsFileAcl;
        set
        {
            if (SetProperty(ref _restrictSettingsFileAcl, value))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>4771 (Kerberos ön kimlik doğrulama hatası) sayılsın mı?</summary>
    public bool IncludeKerberosFailures
    {
        get => _includeKerberosFailures;
        set
        {
            if (SetProperty(ref _includeKerberosFailures, value))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>4740 (hesap kilitlendi) sayılsın mı?</summary>
    public bool IncludeAccountLockouts
    {
        get => _includeAccountLockouts;
        set
        {
            if (SetProperty(ref _includeAccountLockouts, value))
            {
                MarkDirty();
            }
        }
    }

    /// <summary>4648 (açık kimlik bilgisiyle oturum açma) sayılsın mı?</summary>
    public bool IncludeExplicitCredentialLogons
    {
        get => _includeExplicitCredentialLogons;
        set
        {
            if (SetProperty(ref _includeExplicitCredentialLogons, value))
            {
                MarkDirty();
            }
        }
    }

    public bool IsDirty
    {
        get => _isDirty;
        private set => SetProperty(ref _isDirty, value);
    }

    public bool IsBusy
    {
        get => _isBusy;
        private set => SetProperty(ref _isBusy, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    /// <summary>Ayar dosyasını yükler.</summary>
    public async Task LoadAsync()
    {
        var settings = await Task.Run(() => SettingsManager.LoadOrCreate());

        _failedLoginThreshold = settings.FailedLoginThreshold;
        _cameraWarmupMs = settings.Camera.WarmupMs;
        _captureDirectory = settings.CaptureDirectory;
        _maxStoredPhotos = settings.MaxStoredPhotos;
        _retentionDays = settings.EffectiveRetentionDays;
        _burstCount = settings.EffectiveBurstCount;
        _burstIntervalMs = settings.EffectiveBurstIntervalMs;
        _healthReportIntervalSeconds = settings.Monitoring.EffectiveHealthReportIntervalSeconds;
        _ignoredUsersText = string.Join(Environment.NewLine, settings.Monitoring.IgnoredUsers ?? new List<string>());
        _ignoredSourceAddressesText = string.Join(Environment.NewLine, settings.Monitoring.IgnoredSourceAddresses ?? new List<string>());
        _restrictSettingsFileAcl = settings.RestrictSettingsFileAcl;
        _includeKerberosFailures = settings.Monitoring.IncludeKerberosFailures;
        _includeAccountLockouts = settings.Monitoring.IncludeAccountLockouts;
        _includeExplicitCredentialLogons = settings.Monitoring.IncludeExplicitCredentialLogons;

        OnPropertyChanged(nameof(FailedLoginThreshold));
        OnPropertyChanged(nameof(CameraWarmupMs));
        OnPropertyChanged(nameof(CaptureDirectory));
        OnPropertyChanged(nameof(MaxStoredPhotos));
        OnPropertyChanged(nameof(RetentionDays));
        OnPropertyChanged(nameof(BurstCount));
        OnPropertyChanged(nameof(BurstIntervalMs));
        OnPropertyChanged(nameof(HealthReportIntervalSeconds));
        OnPropertyChanged(nameof(IgnoredUsersText));
        OnPropertyChanged(nameof(IgnoredSourceAddressesText));
        OnPropertyChanged(nameof(RestrictSettingsFileAcl));
        OnPropertyChanged(nameof(IncludeKerberosFailures));
        OnPropertyChanged(nameof(IncludeAccountLockouts));
        OnPropertyChanged(nameof(IncludeExplicitCredentialLogons));

        await RefreshCamerasAsync(settings.Camera.DeviceIndex);
        IsDirty = false;
        StatusMessage = $"Ayarlar yüklendi: {AppConstants.SettingsFilePath}";
    }

    private async Task RefreshCamerasAsync()
    {
        await RefreshCamerasAsync(SelectedCamera?.Index ?? 0);
    }

    private async Task RefreshCamerasAsync(int selectIndex)
    {
        IsBusy = true;
        try
        {
            var cameras = await Task.Run(CameraEnumerator.GetCameras);
            Cameras.Clear();
            foreach (var camera in cameras)
            {
                Cameras.Add(camera);
            }

            SelectedCamera = Cameras.FirstOrDefault(c => c.Index == selectIndex) ?? Cameras.FirstOrDefault();
            StatusMessage = $"{Cameras.Count} kamera bulundu.";
        }
        catch (Exception ex)
        {
            _logger.Warn($"Kameralar listelenemedi: {ex.Message}");
            StatusMessage = $"Kameralar listelenemedi: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private void TestCamera()
    {
        var camera = new CameraSettings
        {
            DeviceIndex = SelectedCamera?.Index ?? 0,
            WarmupMs = CameraWarmupMs,
            ResizeWidth = 1280,
            JpegQuality = 85
        };

        PreviewRequested?.Invoke(this, camera);
    }

    private void BrowseFolder()
    {
        var dialog = new Microsoft.Win32.OpenFolderDialog
        {
            Title = "Fotoğrafların kaydedileceği klasörü seçin",
            Multiselect = false
        };

        try
        {
            if (Directory.Exists(CaptureDirectory))
            {
                dialog.InitialDirectory = CaptureDirectory;
            }
        }
        catch
        {
            // Geçersiz yol: varsayılan klasörle aç.
        }

        if (dialog.ShowDialog() == true && !string.IsNullOrWhiteSpace(dialog.FolderName))
        {
            CaptureDirectory = dialog.FolderName;
        }
    }

    private void OpenFolder()
    {
        try
        {
            Directory.CreateDirectory(CaptureDirectory);
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = CaptureDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Klasör açılamadı: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task SaveAsync()
    {
        try
        {
            var settings = await Task.Run(() => SettingsManager.LoadOrCreate());

            settings.Trigger.FailedLoginThreshold = FailedLoginThreshold;
            settings.Camera.DeviceIndex = SelectedCamera?.Index ?? 0;
            settings.Camera.WarmupMs = CameraWarmupMs;
            settings.MaxStoredPhotos = MaxStoredPhotos;
            settings.RetentionDays = RetentionDays;
            settings.Camera.BurstCount = BurstCount;
            settings.Camera.BurstIntervalMs = BurstIntervalMs;
            settings.Monitoring.HealthReportIntervalSeconds = HealthReportIntervalSeconds;
            settings.Monitoring.IgnoredUsers = SplitLines(IgnoredUsersText);
            settings.Monitoring.IgnoredSourceAddresses = SplitLines(IgnoredSourceAddressesText);
            settings.Monitoring.IncludeKerberosFailures = IncludeKerberosFailures;
            settings.Monitoring.IncludeAccountLockouts = IncludeAccountLockouts;
            settings.Monitoring.IncludeExplicitCredentialLogons = IncludeExplicitCredentialLogons;
            settings.RestrictSettingsFileAcl = RestrictSettingsFileAcl;

            if (!string.IsNullOrWhiteSpace(CaptureDirectory))
            {
                Directory.CreateDirectory(CaptureDirectory);
                settings.CaptureDirectory = CaptureDirectory;
            }

            await Task.Run(() => SettingsManager.Save(settings));

            IsDirty = false;
            StatusMessage = $"Kaydedildi {DateTime.Now:HH:mm:ss} — servis değişikliği anında uygular.";
            _logger.Info("Genel ayarlar kaydedildi.");

            if (WindowsIdentityHelper.IsElevated() && Core.ServiceControl.ServiceControlHelper.IsInstalled())
            {
                StatusMessage += " (Yönetici)";
            }
        }
        catch (UnauthorizedAccessException)
        {
            MessageBox.Show(
                $"Ayar dosyasına yazma izni yok:\n{AppConstants.SettingsFilePath}\n\nOturum Kalkanı'nı yönetici olarak çalıştırın.",
                "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
            StatusMessage = "Kaydedilemedi: izin hatası.";
        }
        catch (Exception ex)
        {
            StatusMessage = $"Kaydedilemedi: {ex.Message}";
            MessageBox.Show($"Ayarlar kaydedilemedi: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Error);
        }
    }

    private void ResetToDefaults()
    {
        var confirm = MessageBox.Show(
            "Eşik, kamera ve klasör ayarları varsayılana dönecek. Bildirim ayarlarına dokunulmaz.\n\nDevam edilsin mi?",
            "Varsayılana dön", MessageBoxButton.YesNo, MessageBoxImage.Question);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        FailedLoginThreshold = 2;
        CameraWarmupMs = 1500;
        MaxStoredPhotos = 500;
        RetentionDays = 0;
        BurstCount = 1;
        BurstIntervalMs = 300;
        HealthReportIntervalSeconds = 30;
        IgnoredUsersText = string.Empty;
        IgnoredSourceAddressesText = string.Empty;
        IncludeKerberosFailures = true;
        IncludeAccountLockouts = true;
        IncludeExplicitCredentialLogons = false;
        CaptureDirectory = AppConstants.DefaultCaptureDirectory;
        StatusMessage = "Varsayılan değerler yüklendi. Kaydetmeyi unutmayın.";
    }

    private static List<string> SplitLines(string? text)
        => string.IsNullOrWhiteSpace(text)
            ? new List<string>()
            : text.Split(new[] { '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToList();

    private void MarkDirty()
    {
        IsDirty = true;
        StatusMessage = "Kaydedilmemiş değişiklikler var.";
    }
}
