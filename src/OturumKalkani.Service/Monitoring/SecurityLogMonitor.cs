using System.Diagnostics.Eventing.Reader;
using System.Xml.Linq;
using OturumKalkani.Core.Logging;
using OturumKalkani.Core.Models;

namespace OturumKalkani.Service.Monitoring;

/// <summary>
/// Windows Güvenlik Günlüğü olaylarını <see cref="EventLogWatcher"/> ile (polling yapmadan) dinler.
/// <para>
/// İzlenen olaylar: <c>4625</c> (başarısız oturum açma) ve <c>4624</c> (başarılı oturum açma).
/// Sorgu XPath ile daraltılır; böylece günlükteki diğer yüz binlerce kayıt işlenmez.
/// </para>
/// <para>
/// <b>Session 0 notu:</b> Servis SYSTEM olarak çalıştığında <c>Security</c> günlüğünü okuyabilir.
/// Günlük okunamazsa (ör. denetim ilkesi kapalı ya da yetki yok) servis çökmez; durum günlüğe
/// yazılır ve izleyici belirli aralıklarla yeniden kurulur.
/// </para>
/// </summary>
public sealed class SecurityLogMonitor : IDisposable
{
    private const string SecurityLogName = "Security";

    /// <summary>İzlenecek olay kimliklerinden XPath üretir (başarısızlar + 4624 başarılı giriş).</summary>
    public static string BuildQuery(MonitoringSettings settings)
    {
        var ids = settings.FailureEventIds.Distinct().ToList();
        if (!ids.Contains(4624))
        {
            ids.Add(4624);
        }

        var idFilter = string.Join(" or ", ids.Select(id => $"EventID={id}"));
        return $"*[System[({idFilter}) and Provider[@Name='Microsoft-Windows-Security-Auditing']]]";
    }

    private readonly FileLogger _logger;
    private readonly object _gate = new();
    private readonly SemaphoreSlim _processingGate = new(1, 1);
    private EventLogWatcher? _watcher;
    private System.Threading.Timer? _sweepTimer;
    private readonly List<EventLogWatcher> _fallbackWatchers = new();
    private int _sweeping;
    private bool _disposed;

    // Çalışma anındaki izleme ayarları (hangi olaylar sayılacak, hangi kullanıcı/IP yok sayılacak).
    private MonitoringSettings _monitoring = new();
    private HashSet<int> _failureIds = new() { 4625 };
    private string _eventQuery = BuildQuery(new MonitoringSettings());

    // Aynı kaydın birden çok yoldan (birleşik izleyici + yedek izleyiciler + tarama)
    // işlenmesini engeller. Aksi hâlde tek bir 4625 olayı sayacı iki-üç kez artırabilir.
    private const int DedupeCapacity = 512;
    private readonly object _dedupeGate = new();
    private readonly HashSet<long> _handledRecordIds = new();
    private readonly Queue<long> _handledRecordOrder = new();

    public SecurityLogMonitor(FileLogger logger)
    {
        _logger = logger;
    }

    /// <summary>Başarısız oturum açma (4625) olayı alındığında tetiklenir.</summary>
    public event EventHandler<LoginFailureContext>? FailedLoginDetected;

    /// <summary>Başarılı oturum açma (4624) olayı alındığında tetiklenir.</summary>
    public event EventHandler<DateTimeOffset>? SuccessfulLoginDetected;

    /// <summary>İzleyici etkin mi (günlük açılabildi mi)?</summary>
    public bool IsWatching { get; private set; }

    /// <summary>Son hata (varsa) — arayüz ve günlük için.</summary>
    public string? LastError { get; private set; }

    /// <summary>
    /// İzleyiciyi verilen ayarlarla kurar. Ayarlar boşsa varsayılanlar (yalnızca 4625) kullanılır.
    /// Hata durumunda <c>false</c> döner, istisna fırlatmaz.
    /// </summary>
    public bool Start(MonitoringSettings? settings = null)
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return false;
            }

            _monitoring = settings ?? new MonitoringSettings();
            _monitoring.Normalize();
            _failureIds = _monitoring.FailureEventIds.ToHashSet();
            _eventQuery = BuildQuery(_monitoring);

            StopCore();

            try
            {
                StopFallbackWatchers();

                var query = new EventLogQuery(SecurityLogName, PathType.LogName, _eventQuery)
                {
                    TolerateQueryErrors = true
                };

                _watcher = new EventLogWatcher(query);
                _watcher.EventRecordWritten += OnEventRecordWritten;
                _watcher.Enabled = true;

                // Yedek kanal: tek ID'li iki izleyici. Bazı sistemlerde "or" içeren XPath ile
                // canlı olaylar gelmez; bu ikinci yol o durumda devreye girer.
                StartFallbackWatchers();

                // Son güvenlik ağı: izleyiciler kaçırırsa yeni kayıtları kısa aralıkla tarar.
                _sweepTimer ??= new System.Threading.Timer(_ => SweepNewRecords(), null,
                    TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(5));

                IsWatching = true;
                LastError = null;
                _logger.Info($"Güvenlik günlüğü izleniyor (başarısız: {string.Join(", ", _failureIds.OrderBy(i => i))}; başarılı: 4624).");
                return true;
            }
            catch (UnauthorizedAccessException ex)
            {
                LastError = "Güvenlik günlüğüne erişim reddedildi. Servis SYSTEM hesabıyla çalışmalıdır.";
                _logger.Error(LastError, ex);
            }
            catch (EventLogNotFoundException ex)
            {
                LastError = "Güvenlik günlüğü bulunamadı.";
                _logger.Error(LastError, ex);
            }
            catch (EventLogException ex)
            {
                LastError = $"Güvenlik günlüğü izlenemedi: {ex.Message}";
                _logger.Error(LastError, ex);
            }
            catch (Exception ex)
            {
                LastError = $"Güvenlik günlüğü izleyicisi kurulamadı: {ex.Message}";
                _logger.Error(LastError, ex);
            }

            IsWatching = false;
            return false;
        }
    }

    /// <summary>Son hatalı giriş denemesindeki kullanıcı adı (4624 filtresi için).</summary>
    private string? _lastFailedUser;

    private void OnEventRecordWritten(object? sender, EventRecordWrittenEventArgs e)
    {
        if (e.EventException is not null)
        {
            _logger.Error("Güvenlik günlüğü olayı okunamadı.", e.EventException);
            return;
        }

        var record = e.EventRecord;
        if (record is null)
        {
            return;
        }

        try
        {
            HandleRecord(record);
        }
        finally
        {
            record.Dispose();
        }
    }

    /// <summary>Bir olay kaydını değerlendirir (4625 sayacı artırır, 4624 sıfırlar).</summary>
    private void HandleRecord(EventRecord record)
    {
        try
        {
            // Aynı kayıt numarası daha önce işlendiyse (başka bir izleyici ya da tarama
            // yolu ile) tekrar saymayız.
            if (!TryClaimRecord(record))
            {
                return;
            }

            if (_failureIds.Contains(record.Id))
            {
                var context = ParseFailure(record);

                // Ayarlardaki istisna listesindeyse sayma (ör. yedekleme hesabı, iç ağ taraması).
                if (_monitoring.IsIgnored(context.UserName, context.SourceAddress))
                {
                    _logger.Info($"{record.Id}: yok sayılan kullanıcı/kaynak (kullanıcı: {context.UserName ?? "?"}, kaynak: {context.SourceAddress ?? context.SourceWorkstation ?? "?"}).");
                    return;
                }

                _lastFailedUser = context.UserName;
                _logger.Info($"{record.Id}: hatalı giriş (kullanıcı: {context.UserName ?? "?"}, oturum türü: {context.LogonType?.ToString() ?? "?"}).");
                RaiseSafely(() => FailedLoginDetected?.Invoke(this, context), nameof(FailedLoginDetected));
            }
            else if (record.Id == 4624)
            {
                var occurred = record.TimeCreated.HasValue
                    ? new DateTimeOffset(record.TimeCreated.Value)
                    : DateTimeOffset.Now;

                // Aynı hatalı kullanıcı için "başarılı giriş" görünen olaylar (ör. NTLM doğrulaması,
                // ağ paylaşımına bağlanma) gerçek bir oturum açma değildir; sayaç sıfırlanmaz.
                if (IsLocalOrMachineSuccess(record, _lastFailedUser))
                {
                    _logger.Info("4624: yerel/makine hesabı doğrulaması, sayaç sıfırlanmadı.");
                    return;
                }

                RaiseSafely(() => SuccessfulLoginDetected?.Invoke(this, occurred), nameof(SuccessfulLoginDetected));
            }
        }
        catch (Exception ex)
        {
            _logger.Error("Olay kaydı işlenirken hata.", ex);
        }
    }

    /// <summary>
    /// 4624 olayı, kendi makine hesabı (SYSTEM / DESKTOP-X$) ya da son hatalı denemeyle aynı
    /// kullanıcı hesabı için mi? Bu durumda gerçek bir "oturum açma" sayılmaz.
    /// </summary>
    private static bool IsLocalOrMachineSuccess(EventRecord record, string? lastFailedUser)
    {
        try
        {
            var xml = record.ToXml();
            if (string.IsNullOrWhiteSpace(xml))
            {
                return false;
            }

            var document = XDocument.Parse(xml);
            var data = document.Root?
                .Elements()
                .FirstOrDefault(e => e.Name.LocalName == "EventData")?
                .Elements()
                .Where(e => e.Name.LocalName == "Data")
                .ToDictionary(
                    e => e.Attribute("Name")?.Value ?? string.Empty,
                    e => e.Value,
                    StringComparer.OrdinalIgnoreCase);

            if (data is null)
            {
                return false;
            }

            data.TryGetValue("TargetUserName", out var targetUser);
            data.TryGetValue("LogonType", out var logonTypeText);

            // Yalnızca etkileşimli (2) ve uzak etkileşimli (10) girişler gerçek oturum açmadır.
            var isInteractive = logonTypeText is "2" or "10";
            if (!isInteractive)
            {
                return true;
            }

            if (string.IsNullOrWhiteSpace(targetUser) || targetUser == "-")
            {
                return true;
            }

            // Makine hesabı (ör. DESKTOP-ABC$)
            if (targetUser.EndsWith('$'))
            {
                return true;
            }

            // SYSTEM / yerel hizmet hesapları
            if (targetUser.Equals("SYSTEM", StringComparison.OrdinalIgnoreCase) ||
                targetUser.StartsWith("NT AUTHORITY", StringComparison.OrdinalIgnoreCase) ||
                targetUser.StartsWith("NT SERVICE", StringComparison.OrdinalIgnoreCase) ||
                targetUser.Equals("LOCAL SERVICE", StringComparison.OrdinalIgnoreCase) ||
                targetUser.Equals("NETWORK SERVICE", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            // Aynı hatalı kullanıcı için gelen doğrulama (ör. NTLM) → sıfırlama yok.
            if (!string.IsNullOrWhiteSpace(lastFailedUser) &&
                targetUser.Equals(lastFailedUser, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return false;
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>
    /// 4625 olayının XML'inden kullanıcı, oturum türü ve kaynak iş istasyonunu çıkarır.
    /// Alanlar Türkçe/İngilizce Windows sürümlerinde değişebildiği için "SubjectUserName" yerine
    /// "TargetUserName" ve "IpAddress" gibi standart Data adları kullanılır.
    /// </summary>
    private static LoginFailureContext ParseFailure(EventRecord record)
    {
        string? userName = null;
        string? workstation = null;
        int? logonType = null;
        string? sourceAddress = null;

        try
        {
            var xml = record.ToXml();
            if (!string.IsNullOrWhiteSpace(xml))
            {
                var document = XDocument.Parse(xml);
                var data = document.Root?
                    .Elements()
                    .FirstOrDefault(e => e.Name.LocalName == "EventData")?
                    .Elements()
                    .Where(e => e.Name.LocalName == "Data")
                    .ToDictionary(
                        e => e.Attribute("Name")?.Value ?? string.Empty,
                        e => e.Value,
                        StringComparer.OrdinalIgnoreCase);

                if (data is not null)
                {
                    data.TryGetValue("TargetUserName", out userName);
                    data.TryGetValue("WorkstationName", out workstation);

                    if (data.TryGetValue("IpAddress", out var ip) && !string.IsNullOrWhiteSpace(ip) && ip != "-")
                    {
                        sourceAddress = ip;
                        workstation = string.IsNullOrWhiteSpace(workstation) ? ip : $"{workstation} ({ip})";
                    }

                    if (data.TryGetValue("LogonType", out var logonTypeText) && int.TryParse(logonTypeText, out var parsedLogonType))
                    {
                        logonType = parsedLogonType;
                    }
                }
            }
        }
        catch (Exception)
        {
            // XML ayrıştırılamazsa alanlar boş kalır; sayaç yine de artar.
        }

        // Boş / anlamsız kullanıcı adlarını temizle.
        if (string.IsNullOrWhiteSpace(userName) || userName == "-")
        {
            userName = null;
        }

        return new LoginFailureContext
        {
            AttemptCount = 1,
            OccurredAt = record.TimeCreated.HasValue ? new DateTimeOffset(record.TimeCreated.Value) : DateTimeOffset.Now,
            UserName = userName,
            LogonType = logonType,
            SourceWorkstation = workstation,
            SourceAddress = sourceAddress,
            EventId = record.Id,
            RecordId = record.RecordId
        };
    }

    /// <summary>
    /// Kaydı bu izleyici örneğinde ilk kez mi görüyoruz? Kayıt numarası yoksa (nadir)
    /// tekilleştirme yapılamaz ve kayıt işlenir.
    /// </summary>
    private bool TryClaimRecord(EventRecord record)
    {
        var recordId = record.RecordId;
        if (recordId is null)
        {
            return true;
        }

        lock (_dedupeGate)
        {
            if (!_handledRecordIds.Add(recordId.Value))
            {
                return false;
            }

            _handledRecordOrder.Enqueue(recordId.Value);
            while (_handledRecordOrder.Count > DedupeCapacity)
            {
                _handledRecordIds.Remove(_handledRecordOrder.Dequeue());
            }

            return true;
        }
    }

    private void RaiseSafely(Action action, string eventName)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            _logger.Error($"{eventName} işleyicisinde hata.", ex);
        }
    }

    /// <summary>İzleyiciyi durdurur (servis dururken çağrılır).</summary>
    public void Stop()
    {
        lock (_gate)
        {
            StopCore();
        }
    }

    /// <summary>Tek ID'li iki ek izleyiciyi kurar (yedek kanal).</summary>
    private void StartFallbackWatchers()
    {
        try
        {
            var ids = _failureIds.Concat(new[] { 4624 }).Distinct();
            foreach (var id in ids)
            {
                var query = new EventLogQuery(SecurityLogName, PathType.LogName, $"*[System[(EventID={id})]]")
                {
                    TolerateQueryErrors = true
                };

                var watcher = new EventLogWatcher(query);
                watcher.EventRecordWritten += OnEventRecordWritten;
                watcher.Enabled = true;
                _fallbackWatchers.Add(watcher);
            }

            _logger.Info($"Yedek olay kanalları kuruldu ({string.Join(", ", _failureIds.OrderBy(i => i))} ve 4624 ayrı).");
        }
        catch (Exception ex)
        {
            _logger.Warn($"Yedek olay kanalları kurulamadı: {ex.Message}");
        }
    }

    private void StopFallbackWatchers()
    {
        foreach (var watcher in _fallbackWatchers)
        {
            try
            {
                watcher.Enabled = false;
                watcher.EventRecordWritten -= OnEventRecordWritten;
                watcher.Dispose();
            }
            catch
            {
                // Yoksay: kapanış sırasında hata önemsiz.
            }
        }

        _fallbackWatchers.Clear();
    }

    /// <summary>
    /// Son güvenlik ağı: izleyiciler bir olayı kaçırırsa, günlükteki yeni kayıtları kısa aralıkla
    /// tarar (son 2 dakika). Böylece olay tabanlı dinleme sessizce durursa bile sayaç çalışır.
    /// </summary>
    private void SweepNewRecords()
    {
        if (_disposed || Volatile.Read(ref _sweeping) == 1)
        {
            return;
        }

        Interlocked.Exchange(ref _sweeping, 1);
        try
        {
            var query = new EventLogQuery(SecurityLogName, PathType.LogName, _eventQuery)
            {
                TolerateQueryErrors = true,
                ReverseDirection = true
            };

            using var reader = new EventLogReader(query);
            var since = DateTime.Now.AddMinutes(-2);
            var processed = 0;

            // ReverseDirection: en yeniden en eskiye. Penceredeki tüm kayıtları işleriz;
            // daha önce görülenler TryClaimRecord tarafından atlanır.
            while (processed < 200)
            {
                using var record = reader.ReadEvent();
                if (record is null || !record.TimeCreated.HasValue)
                {
                    break;
                }

                if (record.TimeCreated.Value < since)
                {
                    break;
                }

                processed++;
                HandleRecord(record);
            }
        }
        catch (Exception ex)
        {
            _logger.Warn($"Güvenlik günlüğü taranamadı: {ex.Message}");
        }
        finally
        {
            Interlocked.Exchange(ref _sweeping, 0);
        }
    }

    private void StopCore()
    {
        StopFallbackWatchers();

        if (_watcher is null)
        {
            IsWatching = false;
            return;
        }

        try
        {
            _watcher.Enabled = false;
            _watcher.EventRecordWritten -= OnEventRecordWritten;
            _watcher.Dispose();
        }
        catch (Exception ex)
        {
            _logger.Error("Güvenlik günlüğü izleyicisi kapatılırken hata.", ex);
        }
        finally
        {
            _watcher = null;
            IsWatching = false;
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            StopCore();
        }

        _sweepTimer?.Dispose();
        _processingGate.Dispose();
    }
}
