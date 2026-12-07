using System.Windows;
using System.Windows.Threading;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.Notifications.Channels;
using OturumKalkani.UI.ViewModels;

namespace OturumKalkani.UI.ViewModels;

/// <summary>
/// Ana pencerenin tüm sekmelerini bir arada tutan kök görünüm modeli.
/// </summary>
public sealed class MainViewModel : ObservableObject
{
    private readonly FileLogger _logger;
    private readonly CameraCaptureService _camera;
    private readonly NotificationDispatcher _dispatcher;
    private readonly HttpClient _httpClient;
    private readonly DispatcherTimer _autoSaveTimer;
    private string _windowTitle = "Oturum Kalkanı";
    private int _selectedTabIndex;

    public MainViewModel(FileLogger logger, CameraCaptureService camera, HttpClient httpClient, NotificationDispatcher dispatcher)
    {
        _logger = logger;
        _camera = camera;
        _httpClient = httpClient;
        _dispatcher = dispatcher;

        Dashboard = new DashboardViewModel(logger);
        GeneralSettings = new GeneralSettingsViewModel(logger);
        Notifications = new NotificationSettingsViewModel(logger, httpClient, dispatcher);
        Gallery = new GalleryViewModel(logger);

        Dashboard.SettingsChanged += async (_, _) => await Gallery.RefreshAsync();
        Dashboard.StateChanged += (_, state) => WindowTitle = state == Core.ServiceControl.OturumKalkaniServiceState.Running
            ? "Oturum Kalkanı — koruma etkin"
            : "Oturum Kalkanı";

        // Sekme değişince ilgili veriyi tazele.
        _autoSaveTimer = new DispatcherTimer { Interval = TimeSpan.FromMinutes(2) };
        _autoSaveTimer.Tick += (_, _) => _autoSaveTimer.Stop();
    }

    public DashboardViewModel Dashboard { get; }
    public GeneralSettingsViewModel GeneralSettings { get; }
    public NotificationSettingsViewModel Notifications { get; }
    public GalleryViewModel Gallery { get; }

    public string AppVersion => typeof(MainViewModel).Assembly.GetName().Version?.ToString(3) ?? "1.0.0";

    public string WindowTitle
    {
        get => _windowTitle;
        private set => SetProperty(ref _windowTitle, value);
    }

    public int SelectedTabIndex
    {
        get => _selectedTabIndex;
        set
        {
            if (value == _selectedTabIndex)
            {
                return;
            }

            // Genel Ayarlar'dan çıkarken kaydedilmemiş değişiklik varsa sor; aksi hâlde
            // sekme değişimi LoadAsync ile düzenlemeleri sessizce ezerdi.
            if (_selectedTabIndex == 1 && GeneralSettings.IsDirty)
            {
                var answer = MessageBox.Show(
                    "Genel Ayarlar'da kaydedilmemiş değişiklikler var.\n\nKaydetmek ister misiniz?",
                    "Kaydedilmemiş değişiklikler", MessageBoxButton.YesNo, MessageBoxImage.Question);

                if (answer == MessageBoxResult.Yes)
                {
                    GeneralSettings.SaveCommand.Execute(null);
                }
            }

            if (!SetProperty(ref _selectedTabIndex, value))
            {
                return;
            }

            _ = OnTabChangedAsync(value);
        }
    }

    private async Task OnTabChangedAsync(int index)
    {
        try
        {
            switch (index)
            {
                case 1:
                    await GeneralSettings.LoadAsync();
                    break;
                case 2:
                    await Notifications.LoadAsync();
                    break;
                case 3:
                    await Gallery.RefreshAsync();
                    break;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Sekme yüklenirken hata: {ex.Message}");
        }
    }

    /// <summary>Uygulama açılırken tüm verileri yükler.</summary>
    public async Task InitializeAsync()
    {
        await Dashboard.RefreshAsync();
        Dashboard.StartMonitoring();
        await GeneralSettings.LoadAsync();
        await Notifications.LoadAsync();
        await Gallery.RefreshAsync();
    }

    /// <summary>Uygulama kapanırken çağrılır.</summary>
    public void Shutdown()
    {
        Dashboard.StopMonitoring();
        _autoSaveTimer.Stop();
    }
}
