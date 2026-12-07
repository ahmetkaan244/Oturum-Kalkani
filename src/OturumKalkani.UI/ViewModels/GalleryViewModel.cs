using System.Collections.ObjectModel;
using System.Windows;
using OturumKalkani.Core.Configuration;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;

namespace OturumKalkani.UI.ViewModels;

/// <summary>Yakalananlar sekmesi: kayıt klasöründeki fotoğrafların galerisi.</summary>
public sealed class GalleryViewModel : ObservableObject
{
    private readonly FileLogger _logger;
    private CapturedPhoto? _selectedPhoto;
    private string _captureDirectory = AppConstants.DefaultCaptureDirectory;
    private bool _isBusy;
    private string _statusMessage = "Galeri hazır.";

    public GalleryViewModel(FileLogger logger)
    {
        _logger = logger;
        Photos = new ObservableCollection<CapturedPhoto>();
        RefreshCommand = new AsyncRelayCommand(RefreshAsync);
        OpenFolderCommand = new RelayCommand(OpenFolder);
        DeleteCommand = new AsyncRelayCommand(DeleteSelectedAsync, () => SelectedPhoto is not null);
        DeleteAllCommand = new AsyncRelayCommand(DeleteAllAsync, () => Photos.Count > 0);
    }

    public ObservableCollection<CapturedPhoto> Photos { get; }

    public AsyncRelayCommand RefreshCommand { get; }
    public RelayCommand OpenFolderCommand { get; }
    public AsyncRelayCommand DeleteCommand { get; }
    public AsyncRelayCommand DeleteAllCommand { get; }

    public CapturedPhoto? SelectedPhoto
    {
        get => _selectedPhoto;
        set
        {
            if (SetProperty(ref _selectedPhoto, value))
            {
                DeleteCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(HasSelection));
            }
        }
    }

    public bool HasSelection => SelectedPhoto is not null;

    public string CaptureDirectory
    {
        get => _captureDirectory;
        private set => SetProperty(ref _captureDirectory, value);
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

    public int PhotoCount => Photos.Count;

    /// <summary>Liste boş olduğunda "fotoğraf yok" bilgisini göstermek için.</summary>
    public bool IsEmpty => Photos.Count == 0;

    /// <summary>Klasörü ayarlardan okuyup fotoğrafları listeler.</summary>
    public async Task RefreshAsync()
    {
        IsBusy = true;
        try
        {
            var settings = await Task.Run(() => SettingsManager.LoadOrCreate());
            CaptureDirectory = settings.CaptureDirectory;

            var previousPath = SelectedPhoto?.FilePath;
            var photos = await Task.Run(() => LoadPhotos(CaptureDirectory));

            Photos.Clear();
            foreach (var photo in photos)
            {
                Photos.Add(photo);
            }

            SelectedPhoto = Photos.FirstOrDefault(p => p.FilePath == previousPath) ?? Photos.FirstOrDefault();
            OnPropertyChanged(nameof(PhotoCount));
            OnPropertyChanged(nameof(IsEmpty));
            DeleteAllCommand.RaiseCanExecuteChanged();

            StatusMessage = Photos.Count == 0
                ? $"Henüz fotoğraf yok. Klasör: {CaptureDirectory}"
                : $"{Photos.Count} fotoğraf listelendi.";
        }
        catch (Exception ex)
        {
            _logger.Warn($"Galeri yenilenemedi: {ex.Message}");
            StatusMessage = $"Galeri yenilenemedi: {ex.Message}";
        }
        finally
        {
            IsBusy = false;
        }
    }

    private static List<CapturedPhoto> LoadPhotos(string directory)
    {
        if (!Directory.Exists(directory))
        {
            return new List<CapturedPhoto>();
        }

        return new DirectoryInfo(directory)
            .GetFiles("*.jpg", SearchOption.TopDirectoryOnly)
            .OrderByDescending(f => f.LastWriteTime)
            .Select(f => new CapturedPhoto(f.FullName, new DateTimeOffset(f.LastWriteTime), f.Length))
            .ToList();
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

    private async Task DeleteSelectedAsync()
    {
        var photo = SelectedPhoto;
        if (photo is null)
        {
            return;
        }

        var confirm = MessageBox.Show(
            $"Bu fotoğraf silinecek:\n\n{photo.FileName}\n\nDevam edilsin mi?",
            "Fotoğrafı sil", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var index = Photos.IndexOf(photo);

        try
        {
            await Task.Run(() =>
            {
                if (File.Exists(photo.FilePath))
                {
                    // Dosya kilitliyse (önizleme) önce GC/kilidi bırak.
                    File.Delete(photo.FilePath);
                }
            });

            Photos.Remove(photo);
            SelectedPhoto = Photos.Count == 0 ? null : Photos[Math.Clamp(index, 0, Photos.Count - 1)];
            OnPropertyChanged(nameof(PhotoCount));
            OnPropertyChanged(nameof(IsEmpty));
            DeleteAllCommand.RaiseCanExecuteChanged();
            StatusMessage = $"Silindi: {photo.FileName}";
            _logger.Info($"Fotoğraf silindi: {photo.FileName}");
        }
        catch (Exception ex)
        {
            StatusMessage = $"Silinemedi: {ex.Message}";
            MessageBox.Show($"Fotoğraf silinemedi: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    private async Task DeleteAllAsync()
    {
        if (Photos.Count == 0)
        {
            return;
        }

        var confirm = MessageBox.Show(
            $"{Photos.Count} fotoğrafın tamamı silinecek. Bu işlem geri alınamaz.\n\nDevam edilsin mi?",
            "Tüm fotoğrafları sil", MessageBoxButton.YesNo, MessageBoxImage.Warning);

        if (confirm != MessageBoxResult.Yes)
        {
            return;
        }

        var errors = 0;
        await Task.Run(() =>
        {
            foreach (var photo in Photos.ToList())
            {
                try
                {
                    if (File.Exists(photo.FilePath))
                    {
                        File.Delete(photo.FilePath);
                    }
                }
                catch
                {
                    errors++;
                }
            }
        });

        await RefreshAsync();
        StatusMessage = errors == 0 ? "Tüm fotoğraflar silindi." : $"{errors} fotoğraf silinemedi.";
        _logger.Info($"Galeri temizlendi ({errors} hata).");
    }
}
