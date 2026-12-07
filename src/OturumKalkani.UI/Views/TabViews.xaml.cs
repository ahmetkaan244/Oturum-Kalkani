using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using OturumKalkani.UI.ViewModels;

namespace OturumKalkani.UI.Views;

/// <summary>Kontrol Paneli sekmesi.</summary>
public partial class DashboardView : UserControl
{
    public DashboardView()
    {
        InitializeComponent();
    }
}

/// <summary>Genel Ayarlar sekmesi (arka plan kodu yalnızca küçük arayüz yardımcıları içerir).</summary>
public partial class GeneralSettingsView : UserControl
{
    public GeneralSettingsView()
    {
        InitializeComponent();
    }

    private static bool IsNumericInput(TextCompositionEventArgs e)
        => !e.Text.All(char.IsDigit);

    private void NumberOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = IsNumericInput(e);
    }

    private void IncreaseThreshold_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is GeneralSettingsViewModel vm)
        {
            vm.FailedLoginThreshold = Math.Min(vm.FailedLoginThreshold + 1, 100);
        }
    }

    private void DecreaseThreshold_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is GeneralSettingsViewModel vm)
        {
            vm.FailedLoginThreshold = Math.Max(vm.FailedLoginThreshold - 1, 1);
        }
    }
}

/// <summary>Bildirim Kanalları sekmesi.</summary>
public partial class NotificationSettingsView : UserControl
{
    private NotificationSettingsViewModel? _subscribed;

    public NotificationSettingsView()
    {
        InitializeComponent();

        // PasswordBox.Password bağlanamadığı için yüklenen gizli değerleri elle yansıtırız;
        // aksi hâlde kaydedilmiş şifre/token alanları boş görünürdü.
        DataContextChanged += (_, _) => BindPasswordBoxes();
    }

    private void BindPasswordBoxes()
    {
        if (_subscribed is not null)
        {
            _subscribed.Telegram.PropertyChanged -= OnTelegramChanged;
            _subscribed.Email.PropertyChanged -= OnEmailChanged;
            _subscribed.WhatsApp.PropertyChanged -= OnWhatsAppChanged;
            _subscribed = null;
        }

        if (DataContext is not NotificationSettingsViewModel vm)
        {
            return;
        }

        _subscribed = vm;
        vm.Telegram.PropertyChanged += OnTelegramChanged;
        vm.Email.PropertyChanged += OnEmailChanged;
        vm.WhatsApp.PropertyChanged += OnWhatsAppChanged;
        ApplyPasswords(vm);
    }

    private void ApplyPasswords(NotificationSettingsViewModel vm)
    {
        SetPassword(TelegramTokenBox, vm.Telegram.BotToken);
        SetPassword(EmailPasswordBox, vm.Email.Password);
        SetPassword(WhatsAppTokenBox, vm.WhatsApp.AccessToken);
        SetPassword(TwilioTokenBox, vm.WhatsApp.AuthToken);
    }

    private void OnTelegramChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribed is not null && e.PropertyName == "BotToken")
        {
            SetPassword(TelegramTokenBox, _subscribed.Telegram.BotToken);
        }
    }

    private void OnEmailChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribed is not null && e.PropertyName == "Password")
        {
            SetPassword(EmailPasswordBox, _subscribed.Email.Password);
        }
    }

    private void OnWhatsAppChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_subscribed is null)
        {
            return;
        }

        if (e.PropertyName == "AccessToken")
        {
            SetPassword(WhatsAppTokenBox, _subscribed.WhatsApp.AccessToken);
        }
        else if (e.PropertyName == "AuthToken")
        {
            SetPassword(TwilioTokenBox, _subscribed.WhatsApp.AuthToken);
        }
    }

    private static void SetPassword(PasswordBox box, string? value)
    {
        value ??= string.Empty;
        if (box.Password != value)
        {
            box.Password = value;
        }
    }

    private void NumberOnly_PreviewTextInput(object sender, TextCompositionEventArgs e)
    {
        e.Handled = !e.Text.All(char.IsDigit);
    }

    // PasswordBox, güvenlik nedeniyle Password özelliğini bağlanamaz; köprü kodu kullanılır.
    private void TelegramToken_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && DataContext is NotificationSettingsViewModel vm)
        {
            vm.Telegram.BotToken = box.Password;
        }
    }

    private void EmailPassword_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && DataContext is NotificationSettingsViewModel vm)
        {
            vm.Email.Password = box.Password;
        }
    }

    private void WhatsAppToken_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && DataContext is NotificationSettingsViewModel vm)
        {
            vm.WhatsApp.AccessToken = box.Password;
        }
    }

    private void TwilioToken_PasswordChanged(object sender, RoutedEventArgs e)
    {
        if (sender is PasswordBox box && DataContext is NotificationSettingsViewModel vm)
        {
            vm.WhatsApp.AuthToken = box.Password;
        }
    }
}

/// <summary>Yakalananlar (galeri) sekmesi.</summary>
public partial class GalleryView : UserControl
{
    public GalleryView()
    {
        InitializeComponent();
    }
}
