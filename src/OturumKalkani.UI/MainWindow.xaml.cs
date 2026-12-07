using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using OturumKalkani.Core.Camera;
using OturumKalkani.Core.Logging;
using OturumKalkani.UI.ViewModels;
using OturumKalkani.UI.Views;

namespace OturumKalkani.UI;

/// <summary>
/// Ana pencere. Kapatma (X) düğmesi uygulamayı sonlandırmaz; pencereyi sistem tepsisine gizler.
/// </summary>
public partial class MainWindow : Window
{
    private bool _reallyClose;

    public MainWindow()
    {
        InitializeComponent();

        // Klavye erişilebilirliği: Ctrl+1..4 ile sekmeler, Ctrl+R ile durum yenileme.
        PreviewKeyDown += MainWindow_PreviewKeyDown;
    }

    private void MainWindow_PreviewKeyDown(object sender, System.Windows.Input.KeyEventArgs e)
    {
        if (System.Windows.Input.Keyboard.Modifiers != System.Windows.Input.ModifierKeys.Control || ViewModel is null)
        {
            return;
        }

        switch (e.Key)
        {
            case System.Windows.Input.Key.D1:
            case System.Windows.Input.Key.NumPad1:
                SelectTab(0);
                break;
            case System.Windows.Input.Key.D2:
            case System.Windows.Input.Key.NumPad2:
                SelectTab(1);
                break;
            case System.Windows.Input.Key.D3:
            case System.Windows.Input.Key.NumPad3:
                SelectTab(2);
                break;
            case System.Windows.Input.Key.D4:
            case System.Windows.Input.Key.NumPad4:
                SelectTab(3);
                break;
            case System.Windows.Input.Key.R:
                _ = ViewModel.Dashboard.RefreshAsync();
                break;
            default:
                return;
        }

        e.Handled = true;
    }

    private void SelectTab(int index)
    {
        switch (index)
        {
            case 0: NavDashboard.IsChecked = true; break;
            case 1: NavGeneral.IsChecked = true; break;
            case 2: NavNotifications.IsChecked = true; break;
            case 3: NavGallery.IsChecked = true; break;
        }
    }

    /// <summary>Pencereye bağlı kök görünüm modeli.</summary>
    public MainViewModel? ViewModel => DataContext as MainViewModel;

    /// <summary>Pencereyi gerçekten kapatır (tepsi menüsündeki "Çıkış").</summary>
    public void CloseForReal()
    {
        _reallyClose = true;
        Close();
    }

    /// <summary>Tepsideki "Oturum Kalkanı'nı Aç" seçeneği.</summary>
    public void ShowFromTray()
    {
        Show();
        if (WindowState == WindowState.Minimized)
        {
            WindowState = WindowState.Normal;
        }

        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!_reallyClose)
        {
            // X'e basınca gizle: servis arka planda çalışmaya devam eder.
            e.Cancel = true;
            Hide();
            return;
        }

        ViewModel?.Shutdown();
        base.OnClosing(e);
    }

    private void Nav_Checked(object sender, RoutedEventArgs e)
    {
        if (sender is RadioButton { Tag: string tag } && int.TryParse(tag, out var index) && ViewModel is not null)
        {
            ViewModel.SelectedTabIndex = index;
        }
    }

    private void MinimizeToTray_Click(object sender, RoutedEventArgs e) => Hide();

    private void RefreshGallery_Click(object sender, RoutedEventArgs e)
    {
        if (ViewModel is not null)
        {
            _ = ViewModel.Gallery.RefreshAsync();
        }
    }

    private void OpenSettingsFolder_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo
            {
                FileName = Core.Configuration.AppConstants.ProgramDataDirectory,
                UseShellExecute = true
            });
        }
        catch (Exception ex)
        {
            MessageBox.Show($"Klasör açılamadı: {ex.Message}", "Oturum Kalkanı", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
