# Oturum Kalkanı

Windows Güvenlik Günlüğü'nü izleyen, hatalı oturum açma denemelerinde kameradan fotoğraf çeken ve
(zaman uyumsuz) bildirim gönderen bir Windows güvenlik uygulaması. WPF arayüzü + Windows Servisi.

> Ürün adı **Oturum Kalkanı**'dır. Geriye dönük uyumluluk için namespace, derleme (assembly) adları,
> servis iç adı ve `%ProgramData%\OturumKalkani` veri yolu değiştirilmemiştir.

## Özellikler

- **Olay tabanlı izleme:** `EventLogWatcher` ile 4625 (başarısız oturum açma) ve isteğe bağlı
  olarak 4740 (hesap kilidi), 4771 (Kerberos hatası), 4648 (açık kimlik bilgisi) olaylarını dinler.
- **Sağlık bekçisi:** Servis periyodik olarak `service-health.json` yazar; arayüz izlemenin
  gerçekten çalışıp çalışmadığını gösterir.
- **Kamera yakalama:** Eşik aşıldığında kamera açılır, ısınma süresi beklenir ve ayarlanabilir
  sayıda kare kaydedilir. Fotoğraflar `%ProgramData%\OturumKalkani\Captures` altında tutulur.
- **Saklama politikası:** Adet sınırı ve isteğe bağlı gün bazlı otomatik silme.
- **Bildirim:** Telegram, e-posta (SMTP) ve WhatsApp (Meta Cloud API / Twilio) kanalları.
- **İstisnalar:** Belirli kullanıcılar/IP'ler joker destekli olarak yok sayılabilir.
- **Güvenli ayarlar:** SMTP şifreleri ve API tokenları DPAPI (LocalMachine) ile şifrelenir.
- **Sistem tepsisi:** Pencere kapatılınca uygulama tepside çalışmaya devam eder.

## Gereksinimler

- Windows 10/11 (x64)
- .NET 8 SDK (derleme için) / .NET 8 Desktop Runtime (çalıştırma için)
- Servis kurulumu ve `auditpol` için yönetici izni
- Kamera erişimi

## Proje yapısı

```
src/
  OturumKalkani.Core/      Modeller, ayarlar, kamera, bildirim kanalları, güvenlik yardımcıları
  OturumKalkani.Service/   Windows servisi: güvenlik günlüğü izleme, yakalama, sağlık raporu
  OturumKalkani.UI/        WPF arayüzü (Dashboard, Ayarlar, Bildirimler, Galeri)
tests/
  OturumKalkani.Tests/     Harici paket gerektirmeyen işlevsel test konsolu
```

## Derleme

```powershell
dotnet build OturumKalkani.sln -c Release
```

## Testler

```powershell
dotnet run --project tests/OturumKalkani.Tests -c Release
```

Test konsolu; ayarlar, DPAPI, sayaç/eşik, bildirim dağıtıcısı, kanallar (sahte HTTP), kamera
yakalama akışı (sahte kamera), saklama/seri çekim, servis DI kapsayıcısı gibi işlevleri çalıştırır.
Başarısız test varsa çıkış kodu `1` olur.

## Çalıştırma

Arayüz:

```powershell
dotnet run --project src/OturumKalkani.UI
```

Servis (geliştirme/teşhis):

```powershell
dotnet run --project src/OturumKalkani.Service -- --console
```

Servis yönetimi (yönetici):

```powershell
# Yayımla
dotnet publish src/OturumKalkani.Service -c Release -r win-x64 --self-contained false -o publish/service

# Kur / durum / kaldır
publish/service/OturumKalkani.Service.exe install
publish/service/OturumKalkani.Service.exe status
publish/service/OturumKalkani.Service.exe uninstall
```

## Yapılandırma

Ortak ayar dosyası: `%ProgramData%\OturumKalkani\appsettings.json`.
Arayüzde **Genel Ayarlar** ve **Bildirim Kanalları** sekmelerinden de düzenlenebilir.

| Anahtar | Varsayılan | Açıklama |
|---|---|---|
| `Trigger.FailedLoginThreshold` | 2 | Kaç hatalı denemede yakalama yapılacağı |
| `Trigger.ResetCounterOnSuccess` | true | Başarılı girişte sayaç sıfırlansın mı |
| `Trigger.CooldownSeconds` | 3 | Ardışık yakalamalar arası bekleme |
| `Camera.DeviceIndex` | 0 | Kamera indeksi |
| `Camera.WarmupMs` | 1500 | Kamera ısınma süresi |
| `Camera.ResizeWidth` | 1280 | Kaydedilen görüntü genişliği |
| `Camera.JpegQuality` | 85 | JPEG kalitesi (1-100) |
| `Camera.BurstCount` | 1 | Eşikte çekilecek kare sayısı (1-10) |
| `Camera.BurstIntervalMs` | 300 | Kareler arası bekleme (ms) |
| `MaxStoredPhotos` | 500 | Saklanacak en fazla fotoğraf (0 = sınırsız) |
| `RetentionDays` | 0 | Bu günden eski fotoğrafları sil (0 = kapalı) |
| `RestrictSettingsFileAcl` | false | Ayar dosyasını yalnızca SYSTEM/Administrators ile sınırla |
| `Monitoring.HealthReportIntervalSeconds` | 30 | Sağlık raporu sıklığı |
| `Monitoring.IncludeKerberosFailures` | true | 4771 olaylarını say |
| `Monitoring.IncludeAccountLockouts` | true | 4740 olaylarını say |
| `Monitoring.IncludeExplicitCredentialLogons` | false | 4648 olaylarını say |
| `Monitoring.IgnoredUsers` | [] | Yok sayılacak kullanıcılar (`svc_*` joker) |
| `Monitoring.IgnoredSourceAddresses` | [] | Yok sayılacak IP'ler (`10.0.*` joker) |
| `Notifications.Telegram.*` | - | Bot tokenı, chat kimliği, açıklama |
| `Notifications.Email.*` | - | SMTP sunucusu, kullanıcı, şifre, alıcı |
| `Notifications.WhatsApp.*` | - | Meta veya Twilio sağlayıcı ayarları |

Gizli alanlar (`Email.Password`, `Telegram.BotToken`, `WhatsApp.AccessToken`, `WhatsApp.AuthToken`)
diske yazılmadan önce DPAPI ile şifrelenir.

## Notlar

- Servis `LocalSystem` hesabıyla çalışır ve `Security` günlüğünü okuyabilir.
- Kurulum `auditpol /set /subcategory:"Logon" /failure:enable` ile başarısız oturum açma denetimini
  etkinleştirmeye çalışır; bu olmadan 4625 olayları üretilmez.
- WhatsApp (Twilio) fotoğraf gönderimi için genel bir medya adresi gerektirir; yoksa metin gönderilir.

## Lisans

MIT — bkz. [LICENSE](LICENSE).
