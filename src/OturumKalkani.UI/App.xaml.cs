using System.Windows;
using System.Windows.Threading;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.Notifications.Channels;
using OturumKalkani.Core.ServiceControl;
using OturumKalkani.UI.Services;
using OturumKalkani.UI.ViewModels;
using OturumKalkani.UI.Views;

namespace OturumKalkani.UI;

/// <summary>
/// Uygulama giriş noktası. Bağımlılıkları elle kurar (ağır bir DI paketi gerekmeden),
/// sistem tepsisi simgesini oluşturur ve tek örnek çalışmayı sağlar.
/// </summary>
public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Global\OturumKalkani.UI.SingleInstance";

    private Mutex? _singleInstanceMutex;
    private FileLogger _logger = null!;
    private CameraCaptureService _camera = null!;
    private HttpClient _httpClient = null!;
    private NotificationDispatcher _dispatcher = null!;
    private MainViewModel _viewModel = null!;
    private MainWindow? _mainWindow;
    private TrayIconService? _tray;
    private bool _isExiting;

    /// <summary>
    /// Tek örnek mutex'ini alır. <paramref name="waitForPrevious"/> true ise (yönetici olarak
    /// yeniden başlatma), önceki kopyanın mutex'i bırakması için kısa süre beklenir.
    /// </summary>
    private static Mutex AcquireSingleInstanceMutex(bool waitForPrevious, out bool isFirstInstance)
    {
        if (waitForPrevious)
        {
            // Yükseltilmiş kopya: önceki (yönetici olmayan) kopya mutex'i henüz bırakmamış
            // olabilir; bırakana kadar kısa süre bekleriz. Süre dolarsa yine de devam ederiz,
            // aksi halde kurulum yapılamaz hale gelir.
            var deadline = DateTime.UtcNow.AddSeconds(12);
            while (DateTime.UtcNow < deadline)
            {
                var probe = new Mutex(false, SingleInstanceMutexName);
                bool acquired;
                try
                {
                    acquired = probe.WaitOne(0);
                }
                catch (AbandonedMutexException)
                {
                    acquired = true;
                }

                if (acquired)
                {
                    isFirstInstance = true;
                    return probe;
                }

                probe.Dispose();
                Thread.Sleep(250);
            }

            // Süre doldu: normal mutex'i bekleyen (ve kapanmayan) bir kopya var. Bu kopya
            // kendi adını taşıyan ayrı bir mutex alır ve çalışmaya devam eder; aksi halde
            // yükseltilmiş kopya hiç açılmıyor ve kurulum yapılamıyordu.
            isFirstInstance = true;
            return new Mutex(false, SingleInstanceMutexName + ".Elevated");
        }

        var mutex = new Mutex(true, SingleInstanceMutexName, out var isFirst);
        isFirstInstance = isFirst;
        return mutex;
    }

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        // "--elevated": yönetici olarak yeniden başlatılan kopya. Önceki kopya mutex'i henüz
        // bırakmamış olabilir; bu yüzden birkaç saniye bekleyip devralırız.
        var elevatedRestart = e.Args.Any(a => string.Equals(a, "--elevated", StringComparison.OrdinalIgnoreCase));
        _singleInstanceMutex = AcquireSingleInstanceMutex(elevatedRestart, out var isFirstInstance);
        if (!isFirstInstance)
        {
            MessageBox.Show("Oturum Kalkanı zaten çalışıyor. Sistem tepsisindeki simgeye çift tıklayın.",
                "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Information);
            Shutdown();
            return;
        }

        // Yakalanmayan hataları günlüğe yaz ve uygulamayı düşürme.
        DispatcherUnhandledException += OnDispatcherUnhandledException;
        AppDomain.CurrentDomain.UnhandledException += (_, args) =>
        {
            if (args.ExceptionObject is Exception ex)
            {
                try
                {
                    _logger?.Error("Yakalanmayan hata (AppDomain).", ex);
                }
                catch
                {
                    // Yoksay.
                }
            }
        };
        TaskScheduler.UnobservedTaskException += (_, args) =>
        {
            try
            {
                _logger?.Warn($"Gözlenmeyen görev hatası: {args.Exception.Message}");
            }
            catch
            {
                // Yoksay.
            }

            args.SetObserved();
        };

        try
        {
            _logger = new FileLogger(AppConstants.LogFilePath);
            _logger.Info("Oturum Kalkanı arayüzü başladı.");

            // Ayar dosyası yoksa varsayılanla oluştur (servis de aynı dosyayı kullanır).
            _ = SettingsManager.LoadOrCreate();

            _camera = new CameraCaptureService(_logger);
            _httpClient = new HttpClient { Timeout = TimeSpan.FromSeconds(45) };

            var channels = new INotificationChannel[]
            {
                new TelegramNotificationChannel(_httpClient, _logger),
                new EmailNotificationChannel(_logger),
                new WhatsAppNotificationChannel(_httpClient, _logger)
            };
            _dispatcher = new NotificationDispatcher(channels, _logger);

            _viewModel = new MainViewModel(_logger, _camera, _httpClient, _dispatcher);
            _viewModel.GeneralSettings.PreviewRequested += OnPreviewRequested;

            _mainWindow = new MainWindow { DataContext = _viewModel };
            MainWindow = _mainWindow;

            _tray = new TrayIconService(
                openAction: OpenMainWindow,
                exitAction: ExitApplication,
                galleryAction: OpenGalleryFromTray);

            _viewModel.Dashboard.StateChanged += (_, state) => UpdateTrayStatus(state);

            _mainWindow.Show();
            _ = _viewModel.InitializeAsync();
        }
        catch (Exception ex)
        {
            try
            {
                _logger?.Error("Uygulama başlatılamadı.", ex);
            }
            catch
            {
                // Yoksay.
            }

            MessageBox.Show($"Oturum Kalkanı başlatılamadı:\n\n{ex.Message}\n\nGünlük: {AppConstants.LogFilePath}",
                "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Error);
            Shutdown(1);
        }
    }

    private void OnDispatcherUnhandledException(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        try
        {
            _logger.Error("Yakalanmayan arayüz hatası.", e.Exception);
        }
        catch
        {
            // Yoksay.
        }

        MessageBox.Show($"Beklenmeyen bir hata oluştu:\n\n{e.Exception.Message}\n\nGünlük dosyasına yazıldı.",
            "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        e.Handled = true;
    }

    private void OnPreviewRequested(object? sender, Core.Models.CameraSettings settings)
    {
        try
        {
            var directory = _viewModel.GeneralSettings.CaptureDirectory;
            if (string.IsNullOrWhiteSpace(directory))
            {
                directory = AppConstants.DefaultCaptureDirectory;
            }

            var window = new CameraPreviewWindow(_camera, _logger, settings, directory)
            {
                Owner = _mainWindow,
                WindowStartupLocation = WindowStartupLocation.CenterOwner
            };

            window.Closed += (_, _) => _ = _viewModel.Gallery.RefreshAsync();
            window.ShowDialog();
        }
        catch (Exception ex)
        {
            _logger.Warn($"Kamera önizlemesi açılamadı: {ex.Message}");
            MessageBox.Show($"Kamera önizlemesi açılamadı: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private void UpdateTrayStatus(OturumKalkaniServiceState state)
    {
        var text = state switch
        {
            OturumKalkaniServiceState.Running => "Çalışıyor",
            OturumKalkaniServiceState.Stopped => "Durduruldu",
            OturumKalkaniServiceState.NotInstalled => "Kurulu Değil",
            OturumKalkaniServiceState.Transitioning => "İşleniyor",
            _ => "Bilinmiyor"
        };

        _tray?.UpdateStatus(text);
    }

    private void OpenMainWindow()
    {
        _mainWindow?.ShowFromTray();
    }

    private void OpenGalleryFromTray()
    {
        _mainWindow?.ShowFromTray();
        if (_mainWindow is not null && _viewModel is not null)
        {
            _viewModel.SelectedTabIndex = 3;
            _mainWindow.NavGallery.IsChecked = true;
            _ = _viewModel.Gallery.RefreshAsync();
        }
    }

    private void ExitApplication()
    {
        if (_isExiting)
        {
            return;
        }

        _isExiting = true;

        try
        {
            _tray?.Dispose();
            _viewModel?.Shutdown();
            _mainWindow?.CloseForReal();
        }
        catch (Exception ex)
        {
            try
            {
                _logger.Warn($"Kapanış sırasında hata: {ex.Message}");
            }
            catch
            {
                // Yoksay.
            }
        }

        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        try
        {
            _tray?.Dispose();
            _viewModel?.Shutdown();
            _camera?.Dispose();
            _httpClient?.Dispose();
            _logger?.Info("Oturum Kalkanı arayüzü kapandı.");
            _logger?.Dispose();
        }
        catch
        {
            // Kapanışta istisna fırlatma.
        }
        finally
        {
            try
            {
                try
                {
                    _singleInstanceMutex?.ReleaseMutex();
                }
                catch (ApplicationException)
                {
                    // Mutex bu sürece ait değil; yoksay.
                }

                _singleInstanceMutex?.Dispose();
            }
            catch
            {
                // Mutex başka bir süreç tarafından sahiplenilmemişse yoksay.
            }
        }

        base.OnExit(e);
    }
}
