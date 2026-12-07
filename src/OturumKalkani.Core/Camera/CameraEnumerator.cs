using System.Management;

namespace OturumKalkani.Core.Camera;

/// <summary>
/// Windows'ta (WMI üzerinden) bağlı kameraları listeler.
/// OpenCvSharp cihaz indeksleri sürücü sırasına göre atandığı için indeksler 0..N-1 olarak üretilir.
/// </summary>
public static class CameraEnumerator
{
    /// <summary>WMI'den kamerayı tanımlayan PNP aygıt sınıfı.</summary>
    private const string CameraClassGuid = "{ca3e7ab9-b4c3-4ae6-8251-579ef933890f}";

    /// <summary>Bu adı taşıyan sanal aygıtlar gerçek kamera değildir.</summary>
    private static readonly string[] VirtualCameraMarkers =
    {
        "virtual", "obs", "manycam", "xsplit", "droidcam", "epoccam", "splitcam", "youcam"
    };

    /// <summary>Bağlı kameraları döndürür. WMI kullanılamazsa tahmini bir liste üretir.</summary>
    public static IReadOnlyList<Models.CameraInfo> GetCameras()
    {
        var cameras = new List<Models.CameraInfo>();

        try
        {
            using var searcher = new ManagementObjectSearcher(
                "SELECT Name, PNPDeviceID, Status FROM Win32_PnPEntity " +
                $"WHERE PNPClass = 'Camera' OR PNPClass = 'Image' OR ClassGuid = '{CameraClassGuid}'");

            using var results = searcher.Get();

            foreach (var item in results)
            {
                using (item)
                {
                    var name = item["Name"] as string;
                    if (string.IsNullOrWhiteSpace(name))
                    {
                        continue;
                    }

                    var status = item["Status"] as string;
                    if (!string.IsNullOrEmpty(status) && !status.Equals("OK", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (VirtualCameraMarkers.Any(m => name.Contains(m, StringComparison.OrdinalIgnoreCase)))
                    {
                        continue;
                    }

                    cameras.Add(new Models.CameraInfo(cameras.Count, name, item["PNPDeviceID"] as string));
                }
            }
        }
        catch
        {
            // WMI erişimi yoksa aşağıdaki yedek liste kullanılır.
        }

        if (cameras.Count == 0)
        {
            // Sürücü adlarını bilmesek de OpenCV'nin açabileceği ilk birkaç indeksi göster.
            for (var i = 0; i < 3; i++)
            {
                cameras.Add(new Models.CameraInfo(i, $"Kamera {i + 1} (otomatik algılanamadı)"));
            }
        }

        return cameras;
    }

    /// <summary>
    /// Cihazın gerçekten açılıp açılmadığını hızlıca denetler.
    /// Kamera başka bir uygulama tarafından kullanılıyorsa yanlış negatif dönebilir.
    /// </summary>
    public static bool CanOpen(int deviceIndex, out string? error)
    {
        error = null;
        try
        {
            using var capture = new OpenCvSharp.VideoCapture(deviceIndex, OpenCvSharp.VideoCaptureAPIs.DSHOW);
            if (!capture.IsOpened())
            {
                error = $"Kamera {deviceIndex} açılamadı. Sürücü yüklü değil, cihaz meşgul veya indeks yanlış olabilir.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
    }
}
