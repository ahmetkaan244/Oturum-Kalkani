using System.Net;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Security;

namespace OturumKalkani.Core.Notifications.Channels;

/// <summary>
/// Telegram Bot API üzerinden fotoğraf + açıklama gönderir (<c>sendPhoto</c>).
/// </summary>
public sealed class TelegramNotificationChannel : INotificationChannel
{
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;
    private TelegramSettings _settings = new();

    public TelegramNotificationChannel(HttpClient httpClient, FileLogger logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string DisplayName => "Telegram";

    public bool IsEnabled => _settings.Enabled
                             && !string.IsNullOrWhiteSpace(_settings.BotToken)
                             && !string.IsNullOrWhiteSpace(_settings.ChatId);

    public void Configure(AppSettings settings)
    {
        _settings = settings.Notifications.Telegram;
    }

    public async Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();

        if (!IsEnabled)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "Kanal pasif veya token/chat kimliği eksik.", Elapsed = sw.Elapsed };
        }

        var token = SecretProtector.Unprotect(_settings.BotToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "Bot tokenı çözülemedi.", Elapsed = sw.Elapsed };
        }

        var baseUrl = (_settings.ApiBaseUrl ?? "https://api.telegram.org").TrimEnd('/');
        var caption = context.Render(_settings.Caption);

        try
        {
            if (!string.IsNullOrWhiteSpace(context.PhotoPath) && File.Exists(context.PhotoPath))
            {
                return await SendPhotoAsync(baseUrl, token, caption, context.PhotoPath, sw, cancellationToken).ConfigureAwait(false);
            }

            // Fotoğraf yoksa yalnızca metin gönder.
            using var content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["chat_id"] = _settings.ChatId.Trim(),
                ["text"] = caption
            });

            using var response = await _httpClient.PostAsync($"{baseUrl}/bot{token}/sendMessage", content, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? new NotificationResult { Channel = DisplayName, Success = true, Message = "Metin gönderildi.", Elapsed = sw.Elapsed }
                : new NotificationResult { Channel = DisplayName, Success = false, Message = DescribeError(response.StatusCode, body), Elapsed = sw.Elapsed };
        }
        catch (HttpRequestException ex)
        {
            _logger.Warn($"Telegram: ağ hatası - {ex.Message}");
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"Ağ hatası: {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "İstek zaman aşımına uğradı.", Elapsed = sw.Elapsed };
        }
    }

    private async Task<NotificationResult> SendPhotoAsync(
        string baseUrl,
        string token,
        string caption,
        string photoPath,
        System.Diagnostics.Stopwatch sw,
        CancellationToken cancellationToken)
    {
        using var form = new MultipartFormDataContent();
        form.Add(new StringContent(_settings.ChatId.Trim()), "chat_id");
        form.Add(new StringContent(caption), "caption");

        var bytes = await File.ReadAllBytesAsync(photoPath, cancellationToken).ConfigureAwait(false);
        var photoContent = new ByteArrayContent(bytes);
        photoContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
        form.Add(photoContent, "photo", Path.GetFileName(photoPath));

        using var response = await _httpClient.PostAsync($"{baseUrl}/bot{token}/sendPhoto", form, cancellationToken).ConfigureAwait(false);
        var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

        if (response.IsSuccessStatusCode)
        {
            return new NotificationResult { Channel = DisplayName, Success = true, Message = "Fotoğraf gönderildi.", Elapsed = sw.Elapsed };
        }

        return new NotificationResult
        {
            Channel = DisplayName,
            Success = false,
            Message = DescribeError(response.StatusCode, body),
            Elapsed = sw.Elapsed
        };
    }

    private static string DescribeError(HttpStatusCode statusCode, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("description", out var description))
            {
                return $"{(int)statusCode} - {description.GetString()}";
            }
        }
        catch (JsonException)
        {
            // Gövde JSON değilse ham metnin kısa bir kısmını göster.
        }

        var trimmed = body.Length > 180 ? body[..180] + "…" : body;
        return $"{(int)statusCode} - {trimmed}";
    }
}
