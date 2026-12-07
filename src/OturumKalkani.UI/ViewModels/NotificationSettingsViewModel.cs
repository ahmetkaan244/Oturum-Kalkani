using System.Collections.ObjectModel;
using System.Windows;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Notifications;
using OturumKalkani.Core.Notifications.Channels;
using OturumKalkani.Core.Security;

namespace OturumKalkani.UI.ViewModels;

/// <summary>Bildirim Kanalları sekmesi: Telegram, e-posta ve WhatsApp ayar kartları.</summary>
public sealed class NotificationSettingsViewModel : ObservableObject
{
    private readonly FileLogger _logger;
    private readonly HttpClient _httpClient;
    private readonly NotificationDispatcher _dispatcher;
    internal AppSettings Settings { get; private set; } = new();
    private string _statusMessage = "Ayarlar yükleniyor...";

    public NotificationSettingsViewModel(FileLogger logger, HttpClient httpClient, NotificationDispatcher dispatcher)
    {
        _logger = logger;
        _httpClient = httpClient;
        _dispatcher = dispatcher;

        Telegram = new TelegramSettingsViewModel(logger, this);
        Email = new EmailSettingsViewModel(logger, this);
        WhatsApp = new WhatsAppSettingsViewModel(logger, this);

        SaveCommand = new AsyncRelayCommand(SaveAsync);
        ReloadCommand = new AsyncRelayCommand(LoadAsync);
        TestAllCommand = new AsyncRelayCommand(TestAllAsync);
    }

    public TelegramSettingsViewModel Telegram { get; }
    public EmailSettingsViewModel Email { get; }
    public WhatsAppSettingsViewModel WhatsApp { get; }

    public AsyncRelayCommand SaveCommand { get; }
    public AsyncRelayCommand ReloadCommand { get; }
    public AsyncRelayCommand TestAllCommand { get; }

    public string StatusMessage
    {
        get => _statusMessage;
        private set => SetProperty(ref _statusMessage, value);
    }

    public string SettingsPath => Core.Configuration.AppConstants.SettingsFilePath;

    /// <summary>Test gönderimlerinde kullanılan HTTP istemcisi.</summary>
    internal HttpClient HttpClient => _httpClient;

    /// <summary>Hiçbir kanal etkin değilse ağ isteği yapılmaz bilgisini göstermek için.</summary>
    public bool AnyChannelEnabled => Telegram.Enabled || Email.Enabled || WhatsApp.Enabled;

    public async Task LoadAsync()
    {
        Settings = await Task.Run(() => Core.Configuration.SettingsManager.LoadOrCreate());
        Telegram.Load(Settings.Notifications.Telegram);
        Email.Load(Settings.Notifications.Email);
        WhatsApp.Load(Settings.Notifications.WhatsApp);
        StatusMessage = "Ayarlar yüklendi. Değişiklikten sonra \"Kaydet\"e basın.";
    }

    /// <summary>Görünüm modellerindeki değerleri <see cref="AppSettings"/> içine aktarır.</summary>
    public AppSettings ToSettings()
    {
        Telegram.Apply(Settings.Notifications.Telegram);
        Email.Apply(Settings.Notifications.Email);
        WhatsApp.Apply(Settings.Notifications.WhatsApp);
        return Settings;
    }

    internal async Task SaveAsync()
    {
        try
        {
            var settings = ToSettings();
            await Task.Run(() => Core.Configuration.SettingsManager.Save(settings));

            // Kaydettikten sonra dosyadaki (şifrelenmiş) hâli yeniden yükle ki ekran gerçek durumu göstersin.
            Settings = await Task.Run(() => Core.Configuration.SettingsManager.LoadOrCreate());
            StatusMessage = $"Kaydedildi {DateTime.Now:HH:mm:ss}. Servis ayarları yeniden başlatmadan uygular.";
            _logger.Info("Bildirim ayarları kaydedildi.");
            RaiseChannelChanged();
        }
        catch (Exception ex)
        {
            StatusMessage = $"Kaydedilemedi: {ex.Message}";
            MessageBox.Show(
                $"Bildirim ayarları kaydedilemedi: {ex.Message}\n\nAyar dosyası: {SettingsPath}\nYönetici olarak çalıştırmayı deneyin.",
                "OturumKalkani", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }

    internal void RaiseChannelChanged()
    {
        OnPropertyChanged(nameof(AnyChannelEnabled));
    }

    internal void SetStatus(string message) => StatusMessage = message;

    private async Task TestAllAsync()
    {
        try
        {
            var settings = ToSettings();
            Telegram.Configure(settings);
            Email.Configure(settings);
            WhatsApp.Configure(settings);

            var results = await _dispatcher.DispatchAsync(settings, new NotificationContext
            {
                AttemptCount = 2,
                OccurredAt = DateTimeOffset.Now,
                MachineName = Environment.MachineName,
                CameraName = $"Kamera {settings.Camera.DeviceIndex}"
            });

            if (results.Count == 0)
            {
                StatusMessage = "Hiçbir kanal etkin değil; test için önce bir kanalı açın.";
                return;
            }

            StatusMessage = string.Join(" | ", results.Select(r => $"{r.Channel}: {(r.Success ? "başarılı" : "hata - " + r.Message)}"));
        }
        catch (Exception ex)
        {
            StatusMessage = $"Test hatası: {ex.Message}";
        }
    }

    // ------------------------------------------------------------------ kanal görünüm modelleri

    /// <summary>Tüm kanal kartlarının ortak davranışı.</summary>
    public abstract class ChannelViewModelBase : ObservableObject
    {
        private bool _enabled;
        private bool _isTesting;
        private string _testResult = string.Empty;

        protected ChannelViewModelBase(FileLogger logger, NotificationSettingsViewModel parent)
        {
            Logger = logger;
            Parent = parent;
            TestCommand = new AsyncRelayCommand(TestAsync, () => !IsTesting);
        }

        protected FileLogger Logger { get; }
        protected NotificationSettingsViewModel Parent { get; }

        public AsyncRelayCommand TestCommand { get; }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (SetProperty(ref _enabled, value))
                {
                    Parent.RaiseChannelChanged();
                }
            }
        }

        public bool IsTesting
        {
            get => _isTesting;
            private set
            {
                if (SetProperty(ref _isTesting, value))
                {
                    TestCommand.RaiseCanExecuteChanged();
                }
            }
        }

        public string TestResult
        {
            get => _testResult;
            protected set => SetProperty(ref _testResult, value);
        }

        public abstract void Configure(AppSettings settings);

        protected abstract Task<NotificationResult> SendTestAsync(AppSettings settings, CancellationToken cancellationToken);

        private async Task TestAsync()
        {
            IsTesting = true;
            TestResult = "Gönderiliyor…";
            try
            {
                // Test her zaman güncel ekran değerleriyle yapılır (kaydetmeye gerek yok).
                // Configure(settings) bu kanalı test için zorla etkinleştirir; bu yüzden
                // SendTestAsync'e aynı ayar nesnesi geçirilir (yeniden ToSettings çağrılmaz).
                var settings = Parent.ToSettings();
                Configure(settings);

                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
                var result = await SendTestAsync(settings, timeout.Token);
                TestResult = result.Success
                    ? $"✓ Gönderildi ({result.Elapsed.TotalSeconds:0.0} sn) — {result.Message}"
                    : $"✗ Gönderilemedi — {result.Message}";

                Logger.Info($"Bildirim testi [{result.Channel}]: {(result.Success ? "başarılı" : result.Message)}");
            }
            catch (OperationCanceledException)
            {
                TestResult = "✗ Zaman aşımı. Ağ bağlantısını kontrol edin.";
            }
            catch (Exception ex)
            {
                TestResult = $"✗ Hata: {ex.Message}";
            }
            finally
            {
                IsTesting = false;
            }
        }
    }

    /// <summary>Telegram kanal kartı.</summary>
    public sealed class TelegramSettingsViewModel : ChannelViewModelBase
    {
        private string _botToken = string.Empty;
        private string _chatId = string.Empty;
        private string _caption = string.Empty;

        public TelegramSettingsViewModel(FileLogger logger, NotificationSettingsViewModel parent)
            : base(logger, parent)
        {
        }

        public string BotToken
        {
            get => _botToken;
            set => SetProperty(ref _botToken, value);
        }

        public string ChatId
        {
            get => _chatId;
            set => SetProperty(ref _chatId, value);
        }

        public string Caption
        {
            get => _caption;
            set => SetProperty(ref _caption, value);
        }

        public void Load(TelegramSettings settings)
        {
            Enabled = settings.Enabled;
            BotToken = SecretProtector.Unprotect(settings.BotToken);
            ChatId = settings.ChatId;
            Caption = settings.Caption;
        }

        public void Apply(TelegramSettings settings)
        {
            settings.Enabled = Enabled;
            settings.BotToken = BotToken;
            settings.ChatId = ChatId;
            settings.Caption = Caption;
        }

        public override void Configure(AppSettings settings)
        {
            var telegram = settings.Notifications.Telegram;
            telegram.Enabled = true;
            telegram.BotToken = BotToken;
            telegram.ChatId = ChatId;
            telegram.Caption = Caption;
        }

        protected override Task<NotificationResult> SendTestAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            var channel = new TelegramNotificationChannel(Parent.HttpClient, Logger);
            channel.Configure(settings);
            return channel.SendAsync(new NotificationContext
            {
                AttemptCount = 2,
                OccurredAt = DateTimeOffset.Now,
                CameraName = $"Kamera {settings.Camera.DeviceIndex}",
                TemplateOverride = "OturumKalkani test bildirimi ({tarih})."
            }, cancellationToken);
        }
    }

    /// <summary>E-posta kanal kartı.</summary>
    public sealed class EmailSettingsViewModel : ChannelViewModelBase
    {
        private string _smtpHost = string.Empty;
        private int _smtpPort = 587;
        private bool _useStartTls = true;
        private string _userName = string.Empty;
        private string _password = string.Empty;
        private string _from = string.Empty;
        private string _to = string.Empty;

        public EmailSettingsViewModel(FileLogger logger, NotificationSettingsViewModel parent)
            : base(logger, parent)
        {
        }

        public string SmtpHost
        {
            get => _smtpHost;
            set => SetProperty(ref _smtpHost, value);
        }

        public int SmtpPort
        {
            get => _smtpPort;
            set => SetProperty(ref _smtpPort, value is > 0 and <= 65535 ? value : 587);
        }

        public bool UseStartTls
        {
            get => _useStartTls;
            set => SetProperty(ref _useStartTls, value);
        }

        public string UserName
        {
            get => _userName;
            set => SetProperty(ref _userName, value);
        }

        public string Password
        {
            get => _password;
            set => SetProperty(ref _password, value);
        }

        public string From
        {
            get => _from;
            set => SetProperty(ref _from, value);
        }

        public string To
        {
            get => _to;
            set => SetProperty(ref _to, value);
        }

        public void Load(EmailSettings settings)
        {
            Enabled = settings.Enabled;
            SmtpHost = settings.SmtpHost;
            SmtpPort = settings.SmtpPort;
            UseStartTls = settings.UseStartTls;
            UserName = settings.UserName;
            Password = SecretProtector.Unprotect(settings.Password);
            From = settings.From;
            To = settings.To;
        }

        public void Apply(EmailSettings settings)
        {
            settings.Enabled = Enabled;
            settings.SmtpHost = SmtpHost;
            settings.SmtpPort = SmtpPort;
            settings.UseStartTls = UseStartTls;
            settings.UserName = UserName;
            settings.Password = Password;
            settings.From = string.IsNullOrWhiteSpace(From) ? UserName : From;
            settings.To = To;
        }

        public override void Configure(AppSettings settings)
        {
            var email = settings.Notifications.Email;
            email.Enabled = true;
            email.SmtpHost = SmtpHost;
            email.SmtpPort = SmtpPort;
            email.UseStartTls = UseStartTls;
            email.UserName = UserName;
            email.Password = Password;
            email.From = string.IsNullOrWhiteSpace(From) ? UserName : From;
            email.To = To;
        }

        protected override Task<NotificationResult> SendTestAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            var channel = new EmailNotificationChannel(Logger);
            channel.Configure(settings);
            return channel.SendAsync(new NotificationContext
            {
                AttemptCount = 2,
                OccurredAt = DateTimeOffset.Now,
                CameraName = $"Kamera {settings.Camera.DeviceIndex}"
            }, cancellationToken);
        }
    }

    /// <summary>WhatsApp kanal kartı (Meta / Twilio).</summary>
    public sealed class WhatsAppSettingsViewModel : ChannelViewModelBase
    {
        private WhatsAppProvider _provider = WhatsAppProvider.Meta;
        private string _phoneNumberId = string.Empty;
        private string _accessToken = string.Empty;
        private string _accountSid = string.Empty;
        private string _authToken = string.Empty;
        private string _fromNumber = string.Empty;
        private string _toNumber = string.Empty;
        private string _templateName = string.Empty;

        public WhatsAppSettingsViewModel(FileLogger logger, NotificationSettingsViewModel parent)
            : base(logger, parent)
        {
        }

        public ObservableCollection<WhatsAppProvider> Providers { get; } = new() { WhatsAppProvider.Meta, WhatsAppProvider.Twilio };

        public WhatsAppProvider Provider
        {
            get => _provider;
            set
            {
                if (SetProperty(ref _provider, value))
                {
                    OnPropertyChanged(nameof(IsMeta));
                    OnPropertyChanged(nameof(IsTwilio));
                }
            }
        }

        public bool IsMeta => Provider == WhatsAppProvider.Meta;
        public bool IsTwilio => Provider == WhatsAppProvider.Twilio;

        public string PhoneNumberId
        {
            get => _phoneNumberId;
            set => SetProperty(ref _phoneNumberId, value);
        }

        public string AccessToken
        {
            get => _accessToken;
            set => SetProperty(ref _accessToken, value);
        }

        public string AccountSid
        {
            get => _accountSid;
            set => SetProperty(ref _accountSid, value);
        }

        public string AuthToken
        {
            get => _authToken;
            set => SetProperty(ref _authToken, value);
        }

        public string FromNumber
        {
            get => _fromNumber;
            set => SetProperty(ref _fromNumber, value);
        }

        public string ToNumber
        {
            get => _toNumber;
            set => SetProperty(ref _toNumber, value);
        }

        public string TemplateName
        {
            get => _templateName;
            set => SetProperty(ref _templateName, value);
        }

        public void Load(WhatsAppSettings settings)
        {
            Enabled = settings.Enabled;
            Provider = settings.Provider;
            PhoneNumberId = settings.PhoneNumberId;
            AccessToken = SecretProtector.Unprotect(settings.AccessToken);
            AccountSid = settings.AccountSid;
            AuthToken = SecretProtector.Unprotect(settings.AuthToken);
            FromNumber = settings.FromNumber;
            ToNumber = settings.ToNumber;
            TemplateName = settings.TemplateName;
        }

        public void Apply(WhatsAppSettings settings)
        {
            settings.Enabled = Enabled;
            settings.Provider = Provider;
            settings.PhoneNumberId = PhoneNumberId;
            settings.AccessToken = AccessToken;
            settings.AccountSid = AccountSid;
            settings.AuthToken = AuthToken;
            settings.FromNumber = FromNumber;
            settings.ToNumber = ToNumber;
            settings.TemplateName = TemplateName;
        }

        public override void Configure(AppSettings settings)
        {
            var whatsApp = settings.Notifications.WhatsApp;
            whatsApp.Enabled = true;
            whatsApp.Provider = Provider;
            whatsApp.PhoneNumberId = PhoneNumberId;
            whatsApp.AccessToken = AccessToken;
            whatsApp.AccountSid = AccountSid;
            whatsApp.AuthToken = AuthToken;
            whatsApp.FromNumber = FromNumber;
            whatsApp.ToNumber = ToNumber;
            whatsApp.TemplateName = TemplateName;
        }

        protected override Task<NotificationResult> SendTestAsync(AppSettings settings, CancellationToken cancellationToken)
        {
            var channel = new WhatsAppNotificationChannel(Parent.HttpClient, Logger);
            channel.Configure(settings);
            return channel.SendAsync(new NotificationContext
            {
                AttemptCount = 2,
                OccurredAt = DateTimeOffset.Now,
                CameraName = $"Kamera {settings.Camera.DeviceIndex}"
            }, cancellationToken);
        }
    }
}
