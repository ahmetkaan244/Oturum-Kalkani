using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;
using OturumKalkani.Core.Security;

namespace OturumKalkani.Core.Notifications.Channels;

/// <summary>
/// WhatsApp bildirimi. İki sağlayıcı desteklenir:
/// <list type="bullet">
///   <item><description><b>Meta Cloud API</b> — medya yükleme + <c>/messages</c> uç noktası (şablon ya da metin).</description></item>
///   <item><description><b>Twilio</b> — <c>Messages.json</c> uç noktası, medya URL'si ile.</description></item>
/// </list>
/// <para>
/// WhatsApp, sunucunun fotoğrafa erişebildiği bir medya URL'si beklediği için (Twilio) medya
/// ancak geçici bir genel adres varsa gönderilir; yoksa metin bildirimi gider ve bu durum günlüğe yazılır.
/// Meta Cloud API ise dosyayı doğrudan yükleyebilir.
/// </para>
/// </summary>
public sealed class WhatsAppNotificationChannel : INotificationChannel
{
    private readonly HttpClient _httpClient;
    private readonly FileLogger _logger;
    private WhatsAppSettings _settings = new();

    public WhatsAppNotificationChannel(HttpClient httpClient, FileLogger logger)
    {
        _httpClient = httpClient ?? throw new ArgumentNullException(nameof(httpClient));
        _logger = logger ?? throw new ArgumentNullException(nameof(logger));
    }

    public string DisplayName => _settings.Provider == WhatsAppProvider.Twilio ? "WhatsApp (Twilio)" : "WhatsApp (Meta)";

    public bool IsEnabled
    {
        get
        {
            if (!_settings.Enabled || string.IsNullOrWhiteSpace(_settings.ToNumber))
            {
                return false;
            }

            return _settings.Provider switch
            {
                WhatsAppProvider.Twilio => !string.IsNullOrWhiteSpace(_settings.AccountSid) && !string.IsNullOrWhiteSpace(_settings.AuthToken) && !string.IsNullOrWhiteSpace(_settings.FromNumber),
                _ => !string.IsNullOrWhiteSpace(_settings.PhoneNumberId) && !string.IsNullOrWhiteSpace(_settings.AccessToken)
            };
        }
    }

    public void Configure(AppSettings settings)
    {
        _settings = settings.Notifications.WhatsApp;
    }

    public Task<NotificationResult> SendAsync(NotificationContext context, CancellationToken cancellationToken = default)
    {
        if (!IsEnabled)
        {
            return Task.FromResult(new NotificationResult
            {
                Channel = DisplayName,
                Success = false,
                Message = "Kanal pasif veya zorunlu alanlar (numara, token, telefon kimliği) eksik."
            });
        }

        return _settings.Provider == WhatsAppProvider.Twilio
            ? SendViaTwilioAsync(context, cancellationToken)
            : SendViaMetaAsync(context, cancellationToken);
    }

    // ------------------------------------------------------------------ Meta Cloud API

    private async Task<NotificationResult> SendViaMetaAsync(NotificationContext context, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var token = SecretProtector.Unprotect(_settings.AccessToken);
        if (string.IsNullOrWhiteSpace(token))
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "Meta erişim tokenı çözülemedi.", Elapsed = sw.Elapsed };
        }

        var apiVersion = string.IsNullOrWhiteSpace(_settings.ApiVersion) ? "v20.0" : _settings.ApiVersion.Trim();
        var messageUrl = $"https://graph.facebook.com/{apiVersion}/{_settings.PhoneNumberId.Trim()}/messages";
        var caption = context.Render(_settings.Caption);

        try
        {
            string? mediaId = null;
            if (!string.IsNullOrWhiteSpace(context.PhotoPath) && File.Exists(context.PhotoPath))
            {
                mediaId = await UploadMetaMediaAsync(apiVersion, token, context.PhotoPath, cancellationToken).ConfigureAwait(false);
                if (mediaId is null)
                {
                    _logger.Warn("WhatsApp (Meta): medya yüklenemedi, yalnızca metin gönderilecek.");
                }
            }

            object payload;

            if (!string.IsNullOrWhiteSpace(_settings.TemplateName))
            {
                // Meta, işletme tarafından başlatılan sohbetlerde onaylı şablon zorunlu tutar.
                payload = new
                {
                    messaging_product = "whatsapp",
                    to = _settings.ToNumber.Trim(),
                    type = "template",
                    template = new
                    {
                        name = _settings.TemplateName.Trim(),
                        language = new { code = string.IsNullOrWhiteSpace(_settings.TemplateLanguage) ? "tr" : _settings.TemplateLanguage.Trim() },
                        components = new object[]
                        {
                            new
                            {
                                type = "body",
                                parameters = new object[]
                                {
                                    new { type = "text", text = context.AttemptCount.ToString() },
                                    new { type = "text", text = context.OccurredAt.LocalDateTime.ToString("dd.MM.yyyy HH:mm:ss") }
                                }
                            }
                        }
                    }
                };
            }
            else if (mediaId is not null)
            {
                payload = new
                {
                    messaging_product = "whatsapp",
                    to = _settings.ToNumber.Trim(),
                    type = "image",
                    image = new { id = mediaId, caption }
                };
            }
            else
            {
                payload = new
                {
                    messaging_product = "whatsapp",
                    to = _settings.ToNumber.Trim(),
                    type = "text",
                    text = new { body = caption }
                };
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, messageUrl)
            {
                Content = new StringContent(JsonSerializer.Serialize(payload), Encoding.UTF8, "application/json")
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            if (response.IsSuccessStatusCode)
            {
                return new NotificationResult
                {
                    Channel = DisplayName,
                    Success = true,
                    Message = mediaId is null ? "Metin mesajı gönderildi." : "Fotoğraf gönderildi.",
                    Elapsed = sw.Elapsed
                };
            }

            return new NotificationResult
            {
                Channel = DisplayName,
                Success = false,
                Message = DescribeError(response, body),
                Elapsed = sw.Elapsed
            };
        }
        catch (HttpRequestException ex)
        {
            _logger.Warn($"WhatsApp (Meta): ağ hatası - {ex.Message}");
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"Ağ hatası: {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "İstek zaman aşımına uğradı.", Elapsed = sw.Elapsed };
        }
    }

    private async Task<string?> UploadMetaMediaAsync(string apiVersion, string token, string photoPath, CancellationToken cancellationToken)
    {
        try
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent("whatsapp"), "messaging_product");

            var bytes = await File.ReadAllBytesAsync(photoPath, cancellationToken).ConfigureAwait(false);
            var fileContent = new ByteArrayContent(bytes);
            fileContent.Headers.ContentType = new MediaTypeHeaderValue("image/jpeg");
            form.Add(fileContent, "file", Path.GetFileName(photoPath));

            using var request = new HttpRequestMessage(HttpMethod.Post, $"https://graph.facebook.com/{apiVersion}/{_settings.PhoneNumberId.Trim()}/media")
            {
                Content = form
            };
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
            if (!response.IsSuccessStatusCode)
            {
                _logger.Warn($"WhatsApp (Meta): medya yüklenemedi - {DescribeError(response, body)}");
                return null;
            }

            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("id", out var id) ? id.GetString() : null;
        }
        catch (Exception ex)
        {
            _logger.Warn($"WhatsApp (Meta): medya yüklenirken hata - {ex.Message}");
            return null;
        }
    }

    // ------------------------------------------------------------------ Twilio

    private async Task<NotificationResult> SendViaTwilioAsync(NotificationContext context, CancellationToken cancellationToken)
    {
        var sw = System.Diagnostics.Stopwatch.StartNew();
        var authToken = SecretProtector.Unprotect(_settings.AuthToken);
        if (string.IsNullOrWhiteSpace(authToken))
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "Twilio Auth Token çözülemedi.", Elapsed = sw.Elapsed };
        }

        try
        {
            var caption = context.Render(_settings.Caption);
            var fields = new Dictionary<string, string>
            {
                ["From"] = _settings.FromNumber.Trim(),
                ["To"] = _settings.ToNumber.Trim(),
                ["Body"] = caption
            };

            if (!string.IsNullOrWhiteSpace(context.PhotoPath) && File.Exists(context.PhotoPath))
            {
                _logger.Warn("WhatsApp (Twilio): fotoğraf gönderilemiyor (genel medya adresi yok), yalnızca metin gönderiliyor.");
            }

            using var request = new HttpRequestMessage(
                HttpMethod.Post,
                $"https://api.twilio.com/2010-04-01/Accounts/{_settings.AccountSid.Trim()}/Messages.json")
            {
                Content = new FormUrlEncodedContent(fields)
            };

            var basic = Convert.ToBase64String(Encoding.ASCII.GetBytes($"{_settings.AccountSid.Trim()}:{authToken}"));
            request.Headers.Authorization = new AuthenticationHeaderValue("Basic", basic);

            using var response = await _httpClient.SendAsync(request, cancellationToken).ConfigureAwait(false);
            var body = await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);

            return response.IsSuccessStatusCode
                ? new NotificationResult { Channel = DisplayName, Success = true, Message = "Mesaj gönderildi.", Elapsed = sw.Elapsed }
                : new NotificationResult { Channel = DisplayName, Success = false, Message = DescribeError(response, body), Elapsed = sw.Elapsed };
        }
        catch (HttpRequestException ex)
        {
            _logger.Warn($"WhatsApp (Twilio): ağ hatası - {ex.Message}");
            return new NotificationResult { Channel = DisplayName, Success = false, Message = $"Ağ hatası: {ex.Message}", Elapsed = sw.Elapsed };
        }
        catch (TaskCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new NotificationResult { Channel = DisplayName, Success = false, Message = "İstek zaman aşımına uğradı.", Elapsed = sw.Elapsed };
        }
    }

    private static string DescribeError(HttpResponseMessage response, string body)
    {
        try
        {
            using var document = JsonDocument.Parse(body);
            if (document.RootElement.TryGetProperty("error", out var error))
            {
                if (error.ValueKind == JsonValueKind.Object && error.TryGetProperty("message", out var message))
                {
                    return $"{(int)response.StatusCode} - {message.GetString()}";
                }

                return $"{(int)response.StatusCode} - {error}";
            }
        }
        catch (JsonException)
        {
            // JSON değilse ham metin.
        }

        var trimmed = body.Length > 180 ? body[..180] + "…" : body;
        return $"{(int)response.StatusCode} - {trimmed}";
    }
}
