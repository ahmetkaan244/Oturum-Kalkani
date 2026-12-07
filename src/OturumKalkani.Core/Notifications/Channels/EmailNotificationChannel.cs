using MailKit.Net.Smtp;
using MailKit.Security;
using MimeKit;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Security;

namespace OturumKalkani.Core.Notifications.Channels;

/// <summary>
/// MailKit ile SMTP üzerinden, fotoğrafın ekli olduğu e-posta gönderir.
/// </summary>
public sealed class EmailNotificationChannel : INotificationChannel
{
    private readonly FileLogger _logger;
    private EmailSettings _settings = new();

    public EmailNotificationChannel(FileLogger logger)
    {
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string DisplayName => "E-posta";

    public bool IsEnabled => _settings.Enabled
                             && !string.IsNullOrWhiteSpace(_settings.SmtpHost)
                             && !string.IsNullOrWhiteSpace(_settings.To);

    public void Configure(AppSettings settings)
    {
        _settings = settings.Notifications.Email;
    }

    public async Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (!IsEnabled)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "Kanal pasif veya SMTP sunucusu/alıcı eksik.", Elapsed = sw.Elapsed };
        }

        var password = SecretProtector.Unprotect(_settings.Password);

        try
        {
            var message = BuildMessage(context);

            using var client = new SmtpClient();
            client.Timeout = 40_000;

            var socketOptions = _settings.UseStartTls ? SecureSocketOptions.StartTls : SecureSocketOptions.SslOnConnect;
            await client.ConnectAsync(_settings.SmtpHost.Trim(), _settings.SmtpPort, socketOptions, cancellationToken).ConfigureAwait(false);

            if (!string.IsNullOrWhiteSpace(_settings.UserName))
            {
                await client.AuthenticateAsync(_settings.UserName.Trim(), password, cancellationToken).ConfigureAwait(false);
            }

            await client.SendAsync(message, cancellationToken).ConfigureAwait(false);
            await client.DisconnectAsync(quit: true, cancellationToken).ConfigureAwait(false);

            return new NotificationResult { Channel = DisplayName, Success = true, Message = $"E-posta gönderildi: {_settings.To}", Elapsed = sw.Elapsed };
        }
        catch (AuthenticationException ex)
        {
            _logger.Warn($"E-posta: kimlik doğrulama hatası - {ex.Message}");
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"Kimlik doğrulama başarısız: {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (SmtpCommandException ex)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"SMTP hatası ({ex.StatusCode}): {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (SmtpProtocolException ex)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"SMTP protokol hatası: {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "SMTP isteği zaman aşımına uğradı.", Elapsed = sw.Elapsed };
        }
        catch (Exception ex)
        {
            _logger.Warn($"E-posta gönderilemedi - {ex.Message}");
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"{ex.GetType().Name}: {ex.Message}", Elapsed = sw.Elapsed };
        }
    }

    private MimeMessage BuildMessage(NotificationContext context)
    {
        var message = new MimeMessage();
        var from = !string.IsNullOrWhiteSpace(_settings.From) ? _settings.From : _settings.UserName;

        message.From.Add(MailboxAddress.Parse(from));
        foreach (var recipient in _settings.To.Split(new[] { ',', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            message.To.Add(MailboxAddress.Parse(recipient));
        }

        message.Subject = context.Render(_settings.Subject);
        var builder = new BodyBuilder
        {
            TextBody = context.Render(_settings.Body) + Environment.NewLine + Environment.NewLine + "— OturumKalkani"
        };

        if (!string.IsNullOrWhiteSpace(context.PhotoPath) && File.Exists(context.PhotoPath))
        {
            builder.Attachments.Add(context.PhotoPath);
        }

        message.Body = builder.ToMessageBody();
        return message;
    }
}
